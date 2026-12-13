"""Verified, same-volume replacement of the installed macOS bundle."""
import ctypes
import os
from pathlib import Path, PurePosixPath
import plistlib
import stat
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile

from cpa_mac.backends import github
from cpa_mac.config import SOURCE_VERSION, has_update, host_architecture
from cpa_mac.core.archive import MAX_BYTES, MAX_FILES
from cpa_mac.core.github_mirror import NetworkRoute
from cpa_mac.core.lock import file_lock
from cpa_mac.core.tasks import begin_commit, checkpoint

REPOSITORY = "Xunzi229/CPA-Win-Manager"
BUNDLE = "CPA Mac Manager.app"
IDENTIFIER = "com.routerforme.cpamacmanager"


def select_package(release, arch):
    arch = "x86_64" if arch == "amd64" else arch
    if arch not in ("arm64", "x86_64"):
        raise ValueError("不支持的管理器架构。")
    name = f"CPA-Mac-Manager-{release['tag']}-darwin-{arch}.zip"
    matches = [item for item in release.get("assets", []) if item.get("name") == name]
    if len(matches) != 1:
        raise ValueError("发布页缺少当前架构的唯一 ZIP 安装包，请手动更新。")
    return matches[0]


def check(proxy, prerelease, force):
    release = github.fetch_latest(REPOSITORY, proxy, include_prerelease=prerelease, force=force)
    tag = release["tag"]
    try:
        select_package(release, host_architecture())
        available = True
    except ValueError:
        available = False
    return {"current": SOURCE_VERSION, "latest": tag.removeprefix("v"),
            "has_update": has_update(SOURCE_VERSION, tag), "can_install": available,
            "url": f"https://github.com/{REPOSITORY}/releases/tag/{tag}"}


def validate_archive(path):
    with zipfile.ZipFile(path) as archive:
        if len(archive.infolist()) > MAX_FILES or sum(member.file_size for member in archive.infolist()) > MAX_BYTES:
            raise ValueError("安装包文件数量或解压体积超过限制。")
        names = set()
        for member in archive.infolist():
            relative = PurePosixPath(member.filename)
            if (relative.is_absolute() or not relative.parts or ".." in relative.parts
                    or relative.parts[0] not in (BUNDLE, "__MACOSX")
                    or stat.S_ISLNK(member.external_attr >> 16)
                    or "\\" in member.filename or relative.as_posix().casefold() in names):
                raise ValueError("管理器安装包路径无效或重复。")
            names.add(relative.as_posix().casefold())
        if f"{BUNDLE}/Contents/Info.plist".casefold() not in names:
            raise ValueError("安装包缺少应用信息。")


def verify_bundle(bundle, version, arch):
    contents = bundle / "Contents"
    with (contents / "Info.plist").open("rb") as stream:
        info = plistlib.load(stream)
    if (info.get("CFBundleIdentifier") != IDENTIFIER or info.get("CFBundleShortVersionString") != version
            or info.get("CFBundleExecutable") != "cpa-mac-manager"):
        raise ValueError("管理器标识或版本校验失败。")
    for binary in (contents / "MacOS/cpa-mac-manager", contents / "Resources/cpa-native-worker"):
        if not binary.is_file() or not os.access(binary, os.X_OK):
            raise ValueError("管理器安装包缺少可执行文件。")
        subprocess.run(["/usr/bin/lipo", str(binary), "-verify_arch", arch], check=True, timeout=30)
    subprocess.run(["/usr/bin/codesign", "--verify", "--deep", "--strict", str(bundle)],
                   check=True, timeout=60)


def swap_bundles(current, staged):
    rename_swap = 0x00000002
    swap = ctypes.CDLL(None, use_errno=True).renamex_np
    swap.argtypes = [ctypes.c_char_p, ctypes.c_char_p, ctypes.c_uint]
    if swap(os.fsencode(current), os.fsencode(staged), rename_swap):
        error = ctypes.get_errno()
        raise OSError(error, os.strerror(error), str(current))


def relaunch(current, staged, pid):
    for _ in range(300):
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            break
        time.sleep(0.1)
    else:
        swap_bundles(current, staged)
        raise RuntimeError("原管理器未退出，已恢复原版本。")
    try:
        subprocess.run(["/usr/bin/open", "-n", str(current)], check=True, timeout=30)
    except Exception:
        swap_bundles(current, staged)
        subprocess.run(["/usr/bin/open", "-n", str(current)], check=True, timeout=30)
        raise


def install(request, proxy, cancel, output, report, transfer):
    current = Path(request["source_root"])
    if (sys.platform != "darwin" or current.suffix != ".app" or not current.is_absolute()
            or current.is_symlink() or Path(sys.executable).resolve() != current.resolve() / "Contents/Resources/cpa-native-worker"):
        raise ValueError("请从已安装的管理器应用中更新。")
    pid = int(request["body"]["pid"])
    version = request["body"]["version"]
    if pid <= 1 or not has_update(SOURCE_VERSION, version):
        raise ValueError("管理器版本或进程无效。")
    config = request["config"]
    arch = "x86_64" if host_architecture() == "amd64" else "arm64"
    official = NetworkRoute(str(proxy), report=report)
    release = github.fetch_latest(REPOSITORY, official, include_prerelease=config["prerelease"], force=True)
    if release["tag"].removeprefix("v") != version:
        raise ValueError("发布版本已变化，请重新检查并确认更新。")
    asset = select_package(release, arch)
    digest = github.expected_sha256(release, asset, github.network(official, accept="*/*"))
    if not digest:
        raise ValueError("缺少官方 SHA256，已停止更新。")
    checkpoint(cancel)
    with file_lock(current.parent / ".cpa-manager-update.lock"):
        work = tempfile.mkdtemp(dir=current.parent, prefix=".cpa-update-")
        keep_backup = False
        try:
            archive = Path(work) / "manager.zip"
            github.download_verified(release, asset, archive, proxy, report, cancel, workers=config["download_workers"],
                                     on_transfer=transfer, expected_digest=digest)
            checkpoint(cancel)
            validate_archive(archive)
            subprocess.run(["/usr/bin/ditto", "-x", "-k", str(archive), work], check=True, timeout=120)
            staged = Path(work) / BUNDLE
            verify_bundle(staged, version, arch)
            begin_commit(cancel)
            report(95, "管理器校验通过，正在替换应用并重启。")
            swap_bundles(current, staged)
            keep_backup = True
            try:
                output({"type": "done", "result": {"restart": True}})
            except Exception:
                swap_bundles(current, staged)
                keep_backup = False
                raise
            relaunch(current, staged, pid)
            keep_backup = False
        finally:
            if not keep_backup:
                shutil.rmtree(work, ignore_errors=True)
