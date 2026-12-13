"""Portable archives and dmg/pkg packages from GitHub releases."""
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import tempfile
import time

from cpa_mac.backends import github
from cpa_mac.backends.service import assert_install_directory
from cpa_mac.core.archive import archive_kind, extract_archive, mark_executables
from cpa_mac.core.file_transaction import FileTransaction
from cpa_mac.core.lock import file_lock
from cpa_mac.core.tasks import begin_commit
from cpa_mac.core.macos import (
    install_dmg_app,
    link_to_user_bin,
    open_in_terminal,
    remove_quarantine,
    reveal_in_finder,
    notify,
    stop_directory_processes,
)


METADATA = ".cpa-mac-install.json"


def parse_preserve(value):
    items = []
    for part in (value or "").replace("；", ";").split(";"):
        text = part.strip().replace("\\", "/").strip("/")
        if not text:
            continue
        pieces = text.split("/")
        if any(piece in ("", ".", "..") for piece in pieces):
            raise ValueError("保留路径无效：" + text)
        items.append(text.lower())
    if METADATA.lower() in items:
        raise ValueError("保留路径不能包含安装记录。")
    return items


def installed_tag(directory):
    path = Path(directory) / METADATA
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return ""
    tag = data.get("tag") if isinstance(data, dict) else ""
    return tag if isinstance(tag, str) else ""


def _copy_tree(content, root, preserve, transaction=None):
    if transaction is None:
        with FileTransaction(root) as transaction:
            return _copy_tree(content, root, preserve, transaction)
    files = [path for path in content.rglob("*") if path.is_file() and not path.is_symlink()]
    if not files:
        raise RuntimeError("安装包为空。")
    copied = []
    for path in files:
        relative = path.relative_to(content)
        rel_lower = relative.as_posix().lower()
        if rel_lower in preserve or any(rel_lower.startswith(p + "/") for p in preserve) or relative.parts[0].lower() == METADATA:
            continue
        if any(part == "__MACOSX" or part == ".DS_Store" for part in relative.parts):
            continue
        target = root / relative
        if relative.parts[0].lower() == "update.lock":
            raise ValueError("归档包含管理器锁文件。")
        transaction.replace(path, target)
        remove_quarantine(target)
        copied.append(target)
    if not copied:
        raise RuntimeError("安装包没有可写入的文件。")
    mark_executables(root, candidates=copied)


def install_portable(release, asset, directory, proxy, report, source_root, preserve="", cancel=None, workers=4, on_transfer=None):
    root = assert_install_directory(directory, source_root)
    protected = parse_preserve(preserve)
    root.mkdir(parents=True, exist_ok=True)
    with file_lock(root / "update.lock"), tempfile.TemporaryDirectory(prefix="cpa-mac-app-") as temporary:
        work = Path(temporary)
        blob = work / "download"
        github.download_verified(release, asset, blob, proxy, report, cancel, workers=workers, on_transfer=on_transfer)
        report(80, "下载完成，正在准备安装。")
        content = extract_archive(blob, work / "stage", asset["name"]) if archive_kind(asset["name"]) else None
        filename = Path(asset["name"]).name
        if filename != asset["name"] or filename.lower() in ("", ".", "..", METADATA, "update.lock"):
            raise ValueError("附件名称无效。")
        record = {"repository": release["repository"], "tag": release["tag"], "asset": asset["name"],
                  "installed_at": time.strftime("%Y-%m-%d %H:%M:%S")}
        metadata = work / METADATA
        metadata.write_text(json.dumps(record, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        with FileTransaction(root) as transaction:
            begin_commit(cancel)
            stopped = stop_directory_processes(root)
            if stopped:
                report(82, "已结束安装目录中的进程：" + ", ".join(map(str, stopped)))
            if content is not None:
                _copy_tree(content, root, protected, transaction)
            else:
                target = root / filename
                transaction.replace(blob, target)
                os.chmod(target, 0o755)
                remove_quarantine(target)
            transaction.replace(metadata, root / METADATA)
    report(100, f"安装完成：{release['tag']}。")
    return release["tag"]


def _reusable(path, expected):
    if not path.is_file():
        return False
    if expected:
        return github.file_sha256(path).lower() == expected.lower()
    # GitHub 网页附件大小可能缺失或经过四舍五入，不能据此拒绝本地安装包。
    return path.stat().st_size > 0


def install_package(release, asset, download_dir, proxy, report, cancel=None, workers=4, open_installer=True, downloaded=None, installed_dir="", on_transfer=None):
    filename = Path(asset["name"]).name
    if filename != asset["name"] or filename in ("", ".", ".."):
        raise ValueError("安装包名称不能包含目录。")
    folder = Path(download_dir).expanduser().resolve()
    folder.mkdir(parents=True, exist_ok=True)
    destination = folder / filename
    opener = github.network(proxy, accept="*/*")
    expected = github.expected_sha256(release, asset, opener)
    if destination.is_symlink():
        raise ValueError("安装包目标不能是符号链接。")
    if _reusable(destination, expected):
        begin_commit(cancel)
        report(90, "已复用下载目录中的安装包。")
    else:
        handle = tempfile.NamedTemporaryFile(prefix=".partial-", dir=folder, delete=False)
        temporary = Path(handle.name)
        handle.close()
        try:
            actual_sha = github.download_verified(
                release, asset, temporary, proxy, report, cancel,
                workers=workers, on_transfer=on_transfer, expected_digest=expected,
            )
            begin_commit(cancel)
            os.replace(temporary, destination)
            if downloaded:
                if getattr(downloaded, "_accepts_sha256", False):
                    downloaded(destination, actual_sha)
                else:
                    downloaded(destination)
        finally:
            temporary.unlink(missing_ok=True)
    if not open_installer:
        report(100, f"下载完成：{filename}。")
        return destination
    if destination.suffix.lower() == ".dmg":
        target_dir = Path.home() / "Applications"
        installed = Path(installed_dir).expanduser() if installed_dir else None
        if installed is not None and installed.suffix == ".app" and installed.name not in ("", ".", ".."):
            target_dir = installed.parent
        report(95, "正在安装到本机应用程序目录…")
        install_dmg_app(destination, target_dir=target_dir, report=report)
        return destination
    installed = Path(installed_dir).expanduser() if installed_dir else None
    if installed is not None and installed.suffix == ".app" and installed.is_dir():
        stopped = stop_directory_processes(installed)
        if stopped:
            report(92, "已结束正在运行的程序：" + ", ".join(map(str, stopped)))
    report(95, "正在打开安装包…")
    result = subprocess.run(["open", str(destination)], capture_output=True, text=True, timeout=30)
    if result.returncode:
        detail = (result.stderr or result.stdout or "").strip()
        raise RuntimeError("无法打开安装包" + (f"：{detail}" if detail else "。"))
    report(100, f"已打开 {filename}。")
    return destination


# ==============================================================================
# 免安装软件运行、卸载与安装包清理 (参考 Windows Portable/Installer 实现)
# ==============================================================================

def launch_software(directory):
    root = Path(directory).expanduser().resolve()
    if not root.is_dir():
        raise RuntimeError("软件安装目录不存在，请先安装。")

    # 1. 查找是否存在 .app 应用程序包
    apps = [p for p in root.glob("*.app") if p.is_dir()]
    if not apps:
        apps = [p for p in root.glob("**/*.app") if p.is_dir() and "__MACOSX" not in p.parts]
    if apps:
        app_path = apps[0]
        res = subprocess.run(["open", str(app_path)], capture_output=True, text=True, timeout=15)
        if res.returncode:
            raise RuntimeError(f"无法启动应用 {app_path.name}：{res.stderr or res.stdout}")
        return f"已启动应用程序：{app_path.name}"

    # 2. 查找是否有可执行二进制文件
    binaries = []
    for path in root.glob("*"):
        if path.is_file() and not path.name.startswith(".") and os.access(path, os.X_OK):
            binaries.append(path)
    if not binaries:
        for path in root.glob("**/*"):
            if path.is_file() and not path.name.startswith(".") and "__MACOSX" not in path.parts and os.access(path, os.X_OK):
                binaries.append(path)
                break

    if binaries:
        target = binaries[0]
        # 尝试在 macOS Terminal 中安全运行
        script = (
            "on run argv\n"
            '  tell application "Terminal"\n'
            "    do script (item 1 of argv)\n"
            "    activate\n"
            "  end tell\n"
            "end run"
        )
        res = subprocess.run(["osascript", "-e", script, "--", shlex.quote(str(target.resolve()))], capture_output=True, text=True, timeout=10)
        if res.returncode == 0:
            return f"已在终端中启动：{target.name}"
        # 回退：在访达中高亮定位
        subprocess.run(["open", "-R", str(target)], check=False, timeout=10)
        return f"已在访达中定位：{target.name}"

    subprocess.run(["open", str(root)], check=False, timeout=10)
    return f"已打开目录：{root.name}"


def uninstall_portable(directory, source_root):
    root = Path(directory).expanduser().resolve()
    source = Path(source_root).resolve()
    home = Path.home().resolve()
    if root in (Path(root.anchor), home, source) or source in root.parents:
        raise ValueError("安全保护：不能删除系统根目录、家目录或管理器所在目录。")
    if not root.exists():
        return
    shutil.rmtree(root)


def delete_package_file(download_dir, asset_name):
    if not asset_name:
        return False
    filename = Path(asset_name).name
    if filename != asset_name or filename in ("", ".", ".."):
        return False
    target = Path(download_dir).expanduser().resolve() / filename
    if target.is_file():
        target.unlink(missing_ok=True)
        return True
    return False


def clear_portable_backups(directory):
    root = Path(directory).expanduser().resolve()
    if not root.is_dir():
        return 0
    deleted = 0
    for p in root.iterdir():
        if not p.is_symlink() and p.is_dir() and re.fullmatch(r"\.install-backup-[0-9a-f]{32}", p.name):
            try:
                shutil.rmtree(p)
                deleted += 1
            except OSError:
                pass
    return deleted


# ==============================================================================
# macOS 专属能力：DMG 自动提取安装、CLI 终端软链、访达联动
# ==============================================================================

def install_dmg_to_applications(download_dir, asset_name, target_dir="/Applications", report=None):
    if not asset_name or Path(asset_name).name != asset_name or asset_name in (".", "..") or "\\" in asset_name:
        raise ValueError("安装包名称无效。")
    folder = Path(download_dir).expanduser().resolve()
    dmg_file = folder / asset_name
    if dmg_file.is_symlink() or not dmg_file.resolve().is_relative_to(folder):
        raise ValueError("安装包路径不安全。")
    if not dmg_file.is_file():
        raise FileNotFoundError(f"在下载目录中未找到镜像文件: {asset_name}")
    app_path = install_dmg_app(dmg_file, target_dir=target_dir, report=report)
    notify("macOS 应用安装完成", f"{app_path.name} 已安装至 {target_dir}")
    return str(app_path)


def create_cli_symlink(directory, link_name=""):
    root = Path(directory).expanduser().resolve()
    if not root.is_dir():
        raise RuntimeError("软件安装目录不存在。")
    # 查找主要可执行文件
    binaries = []
    for path in root.glob("*"):
        if path.is_file() and not path.name.startswith(".") and os.access(path, os.X_OK):
            binaries.append(path)
    if not binaries:
        for path in root.glob("**/*"):
            if path.is_file() and not path.name.startswith(".") and "__MACOSX" not in path.parts and os.access(path, os.X_OK):
                binaries.append(path)
                break
    if not binaries:
        raise RuntimeError("在目录中未找到可执行的命令行程序。")
    target_bin = binaries[0]
    remove_quarantine(target_bin)
    link = link_to_user_bin(target_bin, link_name=link_name or target_bin.name)
    notify("终端命令就绪", f"已创建软链接：{link.name} -> {target_bin.name}")
    return str(link)


def open_software_terminal(directory):
    return open_in_terminal(directory)


def reveal_software_in_finder(path):
    return reveal_in_finder(path)
