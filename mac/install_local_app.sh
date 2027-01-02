#!/usr/bin/env bash
# 安装前结束已有的管理器进程，再覆盖到本机应用程序目录。
set -euo pipefail

SRC="${1:?请传入 OpenShelf.app 路径}"
if [[ ! -d "$SRC" ]]; then
    echo "找不到应用程序：$SRC" >&2
    exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PYTHON="${PYTHON:-}"
if [[ -z "$PYTHON" ]]; then
    if [[ -x "$SCRIPT_DIR/.venv/bin/python" ]]; then
        PYTHON="$SCRIPT_DIR/.venv/bin/python"
    else
        PYTHON="python3"
    fi
fi

if [[ -w /Applications ]]; then
    DEST="/Applications/OpenShelf.app"
else
    mkdir -p "${HOME}/Applications"
    DEST="${HOME}/Applications/OpenShelf.app"
fi

"$PYTHON" - "$DEST" "${HOME}/Applications/CPA Mac Manager.app" "/Applications/CPA Mac Manager.app" \
    "${HOME}/Applications/开源软件管理器.app" "/Applications/开源软件管理器.app" <<'PY'
import os
import signal
import subprocess
import sys
import time
from pathlib import Path

apps = [Path(item).resolve() for item in sys.argv[1:] if Path(item).exists()]
if not apps:
    print("没有需要结束的管理器进程。")
    sys.exit(0)

try:
    import psutil
except ImportError:
    psutil = None

if psutil is not None:
    protected = {os.getpid()}
    try:
        protected.update(parent.pid for parent in psutil.Process().parents())
    except psutil.Error:
        pass
    targets = []
    for process in psutil.process_iter(["pid", "exe"]):
        if process.pid in protected:
            continue
        try:
            exe = process.info.get("exe") or process.exe()
            if not exe:
                continue
            candidate = Path(exe).resolve()
            if any(candidate == app or app in candidate.parents for app in apps):
                targets.append(process)
        except (psutil.Error, OSError):
            continue
    for process in targets:
        try:
            process.terminate()
        except psutil.Error:
            pass
    if targets:
        _, alive = psutil.wait_procs(targets, timeout=8)
        for process in alive:
            try:
                process.kill()
            except psutil.Error:
                pass
        print("已结束进程：" + ", ".join(str(process.pid) for process in targets))
    else:
        print("没有需要结束的管理器进程。")
else:
    me = os.getpid()
    killed = []
    ps_out = subprocess.run(["ps", "-axo", "pid=,comm="], capture_output=True, text=True, check=False)
    for line in (ps_out.stdout or "").splitlines():
        parts = line.strip().split(None, 1)
        if len(parts) < 2:
            continue
        try:
            pid = int(parts[0])
        except ValueError:
            continue
        if pid == me:
            continue
        cmd_path = parts[1].strip()
        try:
            candidate = Path(cmd_path).resolve()
        except OSError:
            continue
        if any(candidate == app or app in candidate.parents for app in apps):
            try:
                os.kill(pid, signal.SIGTERM)
                killed.append(pid)
            except OSError:
                pass
    if killed:
        deadline = time.monotonic() + 8.0
        for pid in killed:
            while time.monotonic() < deadline:
                try:
                    os.kill(pid, 0)
                    time.sleep(0.15)
                except OSError:
                    break
            else:
                try:
                    os.kill(pid, signal.SIGKILL)
                except OSError:
                    pass
        print("已结束进程：" + ", ".join(str(pid) for pid in killed))
    else:
        print("没有需要结束的管理器进程。")
PY

rm -rf "$DEST" "${HOME}/Applications/CPA Mac Manager.app" "${HOME}/Applications/开源软件管理器.app"
if [[ -w /Applications ]]; then
    rm -rf "/Applications/CPA Mac Manager.app" "/Applications/开源软件管理器.app"
fi
ditto "$SRC" "$DEST"
xattr -rd com.apple.quarantine "$DEST" >/dev/null 2>&1 || true
echo "已安装到 $DEST"
