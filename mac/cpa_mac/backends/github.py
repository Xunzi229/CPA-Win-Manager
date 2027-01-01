"""GitHub release lookup, macOS asset selection, caching, rate-limit web fallback and verified downloads."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import html
import http.client
import json
import os
import re
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

from cpa_mac.core.tasks import Cancelled, checkpoint
from cpa_mac.core.network import network, read_text
from cpa_mac.core.github_mirror import download_fallback


ARCHIVE_SUFFIXES = (".tar.gz", ".tgz", ".tar.xz", ".tar.bz2", ".zip")
PACKAGE_SUFFIXES = (".dmg", ".pkg")
IGNORED_SUFFIXES = (".sha256", ".sha256sum", ".sig", ".asc", ".digest", ".sbom",
                    ".json", ".txt", ".md", ".sum", ".blockmap", ".yml", ".yaml")


def repository(value):
    if not isinstance(value, str):
        raise ValueError("GitHub 地址必须是文本。")
    text = value.strip()
    if "://" not in text and re.fullmatch(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+", text):
        text = "https://github.com/" + text
    parsed = urllib.parse.urlsplit(text)
    parts = parsed.path.strip("/").split("/")
    if (parsed.scheme != "https" or parsed.netloc.lower() != "github.com"
            or len(parts) < 2 or not all(re.fullmatch(r"[A-Za-z0-9_.-]+", part) for part in parts[:2])):
        raise ValueError("请填写 https://github.com/作者/仓库 或其 Releases 地址。")
    owner, repo = parts[:2]
    repo = repo.removesuffix(".git")
    if owner in (".", "..") or repo in ("", ".", ".."):
        raise ValueError("GitHub 仓库地址无效。")
    return f"https://github.com/{owner}/{repo}"


def owner_repo(value):
    return repository(value).removeprefix("https://github.com/")


def release_repository(repo, url):
    # 仓库迁移只依据 GitHub API 的发布页地址或页面请求的最终地址。
    if isinstance(url, str) and re.match(r"https://github\.com/[^/]+/[^/]+/releases(?:/|$)", url, re.I):
        return repository(url)
    return repo


def release_assets(repo, data):
    repo = release_repository(repo, data.get("html_url"))
    prefix = repo.lower() + "/releases/download/"
    assets = []
    for item in data.get("assets") or []:
        if not isinstance(item, dict):
            continue
        name, url = item.get("name"), item.get("browser_download_url")
        if isinstance(name, str) and name and isinstance(url, str) and url.lower().startswith(prefix):
            assets.append({"name": name, "url": url, "digest": item.get("digest") or "",
                           "size": item.get("size") if type(item.get("size")) is int else None})
    return repo, assets


_search_lock = threading.Lock()
_last_search = float("-inf")


def search_repositories(query, proxy=""):
    global _last_search
    query = query.strip()
    if not query:
        return [], 0
    if len(query) > 256:
        raise ValueError("搜索关键词过长，请缩短后重试。")
    url = "https://api.github.com/search/repositories?" + urllib.parse.urlencode({"q": query, "per_page": 30})
    opener = network(proxy)
    with _search_lock:
        remaining = 1.5 - (time.monotonic() - _last_search)
        if remaining > 0:
            time.sleep(remaining)
        _last_search = time.monotonic()
    try:
        data = json.loads(read_text(opener, url))
    except urllib.error.HTTPError as error:
        if error.code in (403, 429):
            raise RuntimeError("GitHub 搜索请求受限，请稍后重试。") from error
        raise RuntimeError(f"GitHub 搜索失败（HTTP {error.code}）。") from error
    except (OSError, ValueError, UnicodeError) as error:
        raise RuntimeError("无法搜索 GitHub。") from error
    entries, seen = [], set()
    for item in data.get("items") or []:
        full_name = item.get("full_name") if isinstance(item, dict) else ""
        try:
            address = repository("https://github.com/" + full_name)
        except (TypeError, ValueError):
            continue
        if address.casefold() in seen:
            continue
        seen.add(address.casefold())
        description = item.get("description") if isinstance(item.get("description"), str) else ""
        entries.append({"name": address.rsplit("/", 1)[-1], "full_name": owner_repo(address),
                        "description": description or "暂无项目说明", "repository": address})
    total = data.get("total_count")
    return entries, total if type(total) is int else len(entries)


CATALOG_CACHE_TTL = 600
_release_cache = {}
_cache_lock = threading.Lock()


def is_rate_limited(error):
    if isinstance(error, urllib.error.HTTPError):
        if error.code in (403, 429):
            return True
    msg = str(error).lower()
    return "403" in msg or "rate limit" in msg or "rate_limit" in msg


def get_cached_release(repo, include_prerelease=False, max_age=CATALOG_CACHE_TTL):
    try:
        key = (repository(repo).lower(), bool(include_prerelease))
    except ValueError:
        return None
    with _cache_lock:
        entry = _release_cache.get(key)
        if entry:
            ts, release = entry
            if max_age is None or (time.time() - ts < max_age):
                return release
    return None


def set_cached_release(repo, release, include_prerelease=False, timestamp=None):
    if not isinstance(release, dict) or not release.get("tag") or not release.get("assets"):
        return
    try:
        key = (repository(repo).lower(), bool(include_prerelease))
    except ValueError:
        return
    ts = timestamp if timestamp is not None else time.time()
    with _cache_lock:
        _release_cache[key] = (ts, release)


def clear_release_cache(repo=None):
    with _cache_lock:
        if repo is None:
            _release_cache.clear()
        else:
            try:
                rep_key = repository(repo).lower()
                for k in list(_release_cache):
                    if k[0] == rep_key:
                        _release_cache.pop(k, None)
            except ValueError:
                pass


def parse_asset_size(size_str):
    if not size_str:
        return None
    m = re.match(r'([\d.]+)\s*([A-Za-z]+)', size_str.strip())
    if not m:
        return None
    try:
        val = float(m[1])
        unit = m[2].upper()
        units = {'B': 1, 'BYTES': 1, 'KB': 1024, 'MB': 1024**2, 'GB': 1024**3, 'TB': 1024**4}
        return int(val * units.get(unit, 1))
    except (ValueError, TypeError):
        return None


def scrape_expanded_assets(repo, tag, opener):
    repo_url = repository(repo)
    owner_rp = owner_repo(repo_url)
    url = f"https://github.com/{owner_rp}/releases/expanded_assets/{urllib.parse.quote(tag, safe='')}"
    try:
        content, final_url = read_text(opener, url, with_url=True)
        repo_url = release_repository(repo_url, final_url)
    except Exception:
        return []
    items = re.findall(r'<li[^>]*class="[^"]*Box-row[^"]*"[^>]*>(.*?)</li>', content, re.DOTALL)
    assets = []
    for li in items:
        m = re.search(r'href="(?P<path>/[^"]+/releases/download/[^"]+/(?P<name>[^"]+))"', li)
        if not m:
            continue
        path = m.group('path')
        name = html.unescape(m.group('name'))
        url = "https://github.com" + path
        if not url.lower().startswith(repo_url.lower() + "/releases/download/"):
            continue
        digest_m = re.search(r'sha256:([0-9a-fA-F]{64})', li)
        digest = digest_m.group(1).lower() if digest_m else ""
        size_m = re.search(r'>\s*([\d.]+\s*(?:[KMGTP]?B|Bytes))\s*</span>', li, re.IGNORECASE)
        size = parse_asset_size(size_m.group(1)) if size_m else None
        assets.append({"name": name, "url": url, "digest": digest, "size": size})
    return assets


def scrape_latest_release(value, proxy="", include_prerelease=False):
    repo = repository(value)
    opener = network(proxy, accept="text/html")
    try:
        html_text, final_url = read_text(opener, f"{repo}/releases", with_url=True)
        repo = release_repository(repo, final_url)
        owner_rp = owner_repo(repo)
    except Exception as error:
        raise RuntimeError("无法通过网页获取 Release 列表：" + str(error)) from error

    sections = re.findall(r'<section[^>]*>(.*?)</section>', html_text, re.DOTALL)
    if not sections:
        sections = re.findall(r'(<div[^>]*class="[^"]*release[^"]*"[^>]*>.*?)(?=<div[^>]*class="[^"]*release[^"]*"|$)', html_text, re.DOTALL)
    releases_info = []
    seen = set()
    if sections:
        for s in sections:
            tag_m = re.search(r'/releases/tag/([^"\s<>/?#]+)', s) or re.search(rf'/{re.escape(owner_rp)}/releases/expanded_assets/([^"\s<>]+)', s)
            if not tag_m:
                continue
            tag = urllib.parse.unquote(tag_m.group(1))
            if tag in seen:
                continue
            seen.add(tag)
            is_pre = bool(re.search(r'Pre-release', s, re.IGNORECASE))
            releases_info.append((tag, is_pre))
    else:
        tags_raw = re.findall(rf'/{re.escape(owner_rp)}/releases/expanded_assets/([^"\s<>]+)', html_text)
        for t in list(dict.fromkeys(tags_raw)):
            releases_info.append((urllib.parse.unquote(t), False))

    filtered = [item for item in releases_info if include_prerelease or not item[1]]
    if not filtered:
        raise RuntimeError("无法通过网页识别最新版本。")

    tag, is_pre = filtered[0]
    assets = scrape_expanded_assets(repo, tag, opener)
    if not assets:
        raise RuntimeError("此仓库没有可下载附件的 Release。")
    return {"repository": repo, "tag": tag, "assets": assets, "prerelease": is_pre}


def fetch_latest(value, proxy="", include_prerelease=False, force=False):
    repo = repository(value)
    if not force:
        cached = get_cached_release(repo, include_prerelease=include_prerelease)
        if cached:
            if getattr(proxy, "report", None):
                proxy.report(None, f"命中版本缓存：{repo}，跳过联网查询。")
            return cached

    opener = network(proxy)
    endpoint = f"https://api.github.com/repos/{owner_repo(repo)}/releases?per_page=10" if include_prerelease else f"https://api.github.com/repos/{owner_repo(repo)}/releases/latest"
    try:
        data = json.loads(read_text(opener, endpoint))
    except Exception as error:
        if is_rate_limited(error):
            release = scrape_latest_release(repo, proxy=proxy, include_prerelease=include_prerelease)
            set_cached_release(repo, release, include_prerelease=include_prerelease)
            return release
        if isinstance(error, urllib.error.HTTPError) and error.code == 404:
            raise RuntimeError("仓库没有可用的正式 Release。") from error
        raise RuntimeError(f"无法获取 GitHub Release（{error}）。") from error

    target_item = None
    if include_prerelease and isinstance(data, list):
        for it in data:
            if isinstance(it, dict) and not it.get("draft"):
                target_item = it
                break
    elif isinstance(data, dict):
        target_item = data

    if not target_item:
        raise RuntimeError("仓库没有可用的 Release。")

    release_repo, assets = release_assets(repo, target_item)
    tag = target_item.get("tag_name")
    if not isinstance(tag, str) or not tag or not assets:
        raise RuntimeError("此仓库的最新 Release 没有可下载附件。")
    res = {"repository": release_repo, "tag": tag, "assets": assets, "prerelease": bool(target_item.get("prerelease", False))}
    set_cached_release(repo, res, include_prerelease=include_prerelease)
    return res


def asset_pattern(spec, arch):
    token = spec["arch_token"][arch]
    return spec["asset_template"].format(arch=re.escape(token))


def choose_project_asset(assets, spec, arch):
    pattern = asset_pattern(spec, arch)
    matches = [asset for asset in assets if re.search(pattern, asset["name"], re.I)]
    if len(matches) != 1:
        raise RuntimeError(f"找不到匹配当前 Mac 架构（{arch}）的唯一安装包。")
    return matches[0]


def _detect_arch(lower):
    arm = re.search(r"aarch64|arm64", lower) is not None
    intel = re.search(r"x86_64|amd64|x64|(?:macos|darwin|osx)[-_]64(?:[._-]|$)", lower) is not None
    universal = "universal" in lower
    if sum((arm, intel, universal)) > 1:
        return "conflict"
    if arm:
        return "arm64"
    if intel:
        return "amd64"
    if universal:
        return "universal"
    return None


def asset_role(name):
    lower = name.lower()
    if lower.endswith(IGNORED_SUFFIXES):
        return None
    if lower.endswith(PACKAGE_SUFFIXES):
        return "package"
    if lower.endswith(ARCHIVE_SUFFIXES):
        return "portable"
    filename = lower.rsplit("/", 1)[-1]
    if "." not in filename:
        return "binary"
    return None


def recommend(assets, mode, native):
    ranked = []
    for asset in assets:
        role = asset_role(asset["name"])
        if mode == "package":
            if role != "package" and not asset["name"].lower().endswith(".zip"):
                continue
        elif role not in ("portable", "binary"):
            continue
        score = _score(asset["name"], native, mode)
        if score is None:
            continue
        ranked.append((score, asset["name"].lower(), asset))
    if not ranked:
        return None
    ranked.sort(key=lambda item: (item[0], item[1]))
    return ranked[0][2]


def _score(name, native, mode):
    lower = name.lower()
    mac = re.search(r"darwin|macos|osx|apple", lower) is not None
    foreign = re.search(r"windows|win32|win64|(?<![a-z0-9])linux(?![a-z0-9])|freebsd|android", lower) is not None
    if foreign and not mac:
        return None
    arch = _detect_arch(lower)
    if arch == "conflict" or arch not in (None, "universal", native):
        return None
    mac_rank = 0 if mac else 1
    arch_rank = 0 if arch == native else 1 if arch == "universal" else 2
    if mode == "portable":
        kind_rank = 0 if asset_role(name) == "portable" else 1
    else:
        kind_rank = 0 if lower.endswith(".dmg") else 1 if lower.endswith(".pkg") else 2
    return mac_rank, arch_rank, kind_rank


def expected_sha256(release, asset, opener):
    raw_digest = (asset.get("digest") or "").strip()
    match = re.fullmatch(r"(?:sha256:)?([a-fA-F0-9]{64})", raw_digest)
    if match:
        return match[1]
    sums = [item for item in release["assets"] if item["name"].lower() in
            ("checksums.txt", "sha256sums.txt", "sha256sums")]
    sidecar = [item for item in release["assets"]
               if item["name"].lower() in (asset["name"].lower() + ".sha256", asset["name"].lower() + ".sha256sum")]
    if len(sums) == 1:
        text = read_text(opener, sums[0]["url"])
    elif len(sidecar) == 1:
        text = read_text(opener, sidecar[0]["url"])
    else:
        return None
    escaped_name = re.escape(asset["name"])
    values = re.findall(r"(?im)^([a-fA-F0-9]{64})\s+\*?(?:\./)?" + escaped_name + r"\s*$", text)
    if len(values) != 1:
        values = re.findall(r"(?im)^SHA256\s*\(\s*(?:\./)?" + escaped_name + r"\s*\)\s*=\s*([a-fA-F0-9]{64})\s*$", text)
    if len(values) != 1 and len(sidecar) == 1:
        bare = re.findall(r"(?im)^([a-fA-F0-9]{64})\s*$", text.strip())
        if len(bare) == 1:
            return bare[0]
    if len(values) != 1:
        raise RuntimeError("校验文件缺少所选附件的唯一 SHA256。")
    return values[0]


def file_sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as source:
        while chunk := source.read(1024 * 1024):
            digest.update(chunk)
    return digest.hexdigest()


class _RangeUnsupportedError(RuntimeError):
    pass


def _download_stream(opener, url, destination, report, cancel, on_transfer=None):
    digest = hashlib.sha256()
    req = urllib.request.Request(url, headers={"Accept-Encoding": "identity"})
    with opener.open(req, timeout=60) as response, destination.open("wb") as output:
        total = int(response.headers.get("Content-Length") or 0)
        received, last = 0, 0.0
        if on_transfer:
            on_transfer(0, total)
        while chunk := response.read(256 * 1024):
            if cancel is not None and cancel.is_set():
                raise Cancelled()
            output.write(chunk)
            digest.update(chunk)
            received += len(chunk)
            now = time.monotonic()
            if now - last >= 0.1 or received == total:
                size = f"{received / 1048576:.1f} MB"
                if total:
                    size += f" / {total / 1048576:.1f} MB"
                report(10 + 60 * received / total if total else None, "正在下载：" + size)
                if on_transfer:
                    on_transfer(received, total)
                last = now
        if total and received != total:
            raise RuntimeError("下载不完整，请重试。")
    return digest.hexdigest()


def _download_chunked(opener, url, destination, total_size, workers, report, cancel, on_transfer=None, etag=""):
    effective_workers = min(workers, max(1, total_size // (2 * 1024 * 1024)))
    chunk_size = (total_size + effective_workers - 1) // effective_workers
    parts = []
    for i in range(effective_workers):
        start = i * chunk_size
        end = min(total_size - 1, (i + 1) * chunk_size - 1)
        if start <= end:
            parts.append((start, end))

    destination.parent.mkdir(parents=True, exist_ok=True)
    with destination.open("wb") as f:
        f.truncate(total_size)

    lock = threading.Lock()
    abort = threading.Event()
    received = 0
    last_report = 0.0
    if on_transfer:
        on_transfer(0, total_size)

    def download_range(start, end):
        nonlocal received, last_report
        expected_len = end - start + 1
        last_error = None
        for attempt in range(3):
            if cancel is not None and cancel.is_set():
                abort.set()
                raise Cancelled()
            if abort.is_set():
                raise RuntimeError("并发分块下载已中止。")
            written_in_attempt = 0
            headers = {"Range": f"bytes={start}-{end}", "Accept-Encoding": "identity"}
            if etag:
                headers["If-Range"] = etag
            req = urllib.request.Request(url, headers=headers)
            try:
                with opener.open(req, timeout=60) as resp:
                    status = getattr(resp, "status", None) or getattr(resp, "code", None)
                    if status != 206:
                        abort.set()
                        raise _RangeUnsupportedError(f"服务端不支持断点分块（HTTP {status}）。")
                    cr = resp.headers.get("Content-Range", "")
                    cr_match = re.match(r"bytes\s+(\d+)-(\d+)/(\d+|\*)", cr.strip(), re.I)
                    if cr_match:
                        cr_start, cr_end = int(cr_match.group(1)), int(cr_match.group(2))
                        cr_total = cr_match.group(3)
                        if cr_start != start or cr_end != end or (cr_total != "*" and int(cr_total) != total_size):
                            abort.set()
                            raise _RangeUnsupportedError("服务端返回的 Content-Range 与请求分块不匹配。")
                    if etag:
                        resp_etag = (resp.headers.get("ETag") or "").strip()
                        if resp_etag and resp_etag != etag:
                            abort.set()
                            raise RuntimeError("远程文件在下载期间发生变化，请重试。")
                    with destination.open("r+b") as out:
                        out.seek(start)
                        while chunk := resp.read(128 * 1024):
                            if cancel is not None and cancel.is_set():
                                abort.set()
                                raise Cancelled()
                            if abort.is_set():
                                raise RuntimeError("并发分块下载已中止。")
                            if written_in_attempt + len(chunk) > expected_len:
                                abort.set()
                                raise RuntimeError("分块响应数据超出预期范围。")
                            out.write(chunk)
                            written_in_attempt += len(chunk)
                            with lock:
                                received += len(chunk)
                                now = time.monotonic()
                                if now - last_report >= 0.1 or received == total_size:
                                    size = f"{received / 1048576:.1f} MB / {total_size / 1048576:.1f} MB"
                                    report(10 + 60 * received / total_size, f"正在并发下载（{len(parts)} 分块）：" + size)
                                    if on_transfer:
                                        on_transfer(received, total_size)
                                    last_report = now
                if written_in_attempt != expected_len:
                    raise http.client.IncompleteRead(b"", expected_len - written_in_attempt)
                return
            except (_RangeUnsupportedError, urllib.error.HTTPError):
                raise
            except Exception as err:
                if "任务已取消" in str(err):
                    abort.set()
                    raise
                if written_in_attempt:
                    with lock:
                        received = max(0, received - written_in_attempt)
                last_error = err
                if attempt < 2 and not abort.is_set():
                    time.sleep(0.3 * (attempt + 1))
                    continue
                abort.set()
                raise
        if last_error is not None:
            abort.set()
            raise last_error

    with ThreadPoolExecutor(max_workers=len(parts)) as pool:
        futures = [pool.submit(download_range, s, e) for s, e in parts]
        for f in futures:
            f.result()

    return file_sha256(destination)


def download(url, destination, report, proxy="", cancel=None, workers=4, on_transfer=None):
    opener = network(proxy, accept="*/*")
    failure = None
    workers = max(1, min(16, int(workers) if workers else 4))
    for attempt in range(2):
        checkpoint(cancel)
        destination.unlink(missing_ok=True)
        try:
            # 探测 Range 支持与文件大小
            if workers > 1:
                try:
                    probe_req = urllib.request.Request(url, headers={"Range": "bytes=0-0", "Accept-Encoding": "identity"})
                    with opener.open(probe_req, timeout=20) as probe_resp:
                        status = getattr(probe_resp, "status", None) or getattr(probe_resp, "code", None)
                        cr = probe_resp.headers.get("Content-Range", "")
                        etag = (probe_resp.headers.get("ETag") or "").strip()
                        total_m = re.search(r"/(\d+)$", cr)
                        if status == 206 and total_m:
                            total = int(total_m.group(1))
                            if total >= 2 * 1024 * 1024:
                                try:
                                    return _download_chunked(opener, url, destination, total, workers, report, cancel, on_transfer, etag=etag)
                                except _RangeUnsupportedError:
                                    destination.unlink(missing_ok=True)
                except urllib.error.HTTPError as http_err:
                    if http_err.code not in (405, 416, 501):
                        raise
                except _RangeUnsupportedError:
                    destination.unlink(missing_ok=True)
                except Exception:
                    checkpoint(cancel)
            checkpoint(cancel)
            return _download_stream(opener, url, destination, report, cancel, on_transfer)
        except urllib.error.HTTPError:
            destination.unlink(missing_ok=True)
            raise
        except (urllib.error.URLError, http.client.HTTPException, TimeoutError, OSError) as error:
            failure = error
            destination.unlink(missing_ok=True)
            if attempt == 0:
                time.sleep(0.4)
    raise RuntimeError("下载失败，请检查网络或代理后重试。") from failure


@download_fallback
def download_verified(release, asset, destination, proxy, report, cancel=None, workers=4, on_transfer=None, expected_digest=None):
    report(None, f"准备下载：{asset['name']} | 发布版本={release.get('tag', '未知')} | 目标={destination}")
    opener = network(proxy, accept="*/*")
    expected = expected_digest if expected_digest is not None else expected_sha256(release, asset, opener)
    try:
        actual = download(asset["url"], destination, report, proxy, cancel, workers=workers, on_transfer=on_transfer)
    finally:
        if on_transfer:
            on_transfer(None, None)
    report(None, f"SHA256：实际={actual}；发布者预期={expected or '未提供'}")
    if expected and actual.lower() != expected.lower():
        destination.unlink(missing_ok=True)
        raise RuntimeError("SHA256 校验失败，已删除下载文件。")
    return actual
