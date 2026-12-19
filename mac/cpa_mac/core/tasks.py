"""Cooperative download controls and worker diagnostics."""
import subprocess
import threading
import urllib.error

from cpa_mac.core.github_mirror import safe_log_text


class Cancelled(RuntimeError):
    def __init__(self):
        super().__init__("任务已取消。")


class TaskControl:
    def __init__(self, emit):
        self._condition = threading.Condition()
        self._paused = False
        self._cancelled = False
        self._committing = False
        self._emit = emit

    def command(self, command):
        with self._condition:
            if command == "cancel":
                self._cancelled = True
                self._paused = False
            elif command in ("pause", "resume") and not self._cancelled and not self._committing:
                self._paused = command == "pause"
            self._condition.notify_all()

    def is_set(self):
        with self._condition:
            self._condition.wait_for(lambda: not self._paused)
            return self._cancelled and not self._committing

    def begin_commit(self):
        with self._condition:
            self._condition.wait_for(lambda: not self._paused)
            if self._committing:
                return
            if self._cancelled:
                raise Cancelled()
            self._committing = True
            self._emit({"type": "commit", "active": True})

    def finish_item(self):
        with self._condition:
            if self._committing:
                self._committing = False
                self._emit({"type": "commit", "active": False})


def checkpoint(control):
    if control is not None and control.is_set():
        raise Cancelled()


def begin_commit(control):
    if isinstance(control, TaskControl):
        control.begin_commit()
    else:
        checkpoint(control)


def failure_event(error):
    if isinstance(error, Cancelled) or str(error) == "任务已取消。":
        kind = "取消"
    elif isinstance(error, (TimeoutError, subprocess.TimeoutExpired)):
        kind = "超时"
    elif isinstance(error, (urllib.error.URLError, ConnectionError)):
        kind = "网络"
    elif isinstance(error, PermissionError):
        kind = "权限"
    elif isinstance(error, OSError):
        kind = "文件"
    elif isinstance(error, ValueError) or "校验" in str(error):
        kind = "校验"
    elif isinstance(error, subprocess.SubprocessError):
        kind = "系统"
    elif error.__cause__:
        kind = failure_event(error.__cause__)["category"]
    else:
        kind = "操作"
    message = str(error) or type(error).__name__
    if error.__cause__ and str(error.__cause__) not in message:
        message += " · " + str(error.__cause__)
    return {"type": "done", "error": safe_log_text(message), "category": kind}
