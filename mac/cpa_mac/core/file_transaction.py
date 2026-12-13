"""Same-directory file replacement with rollback for multi-file installs."""
import os
from pathlib import Path
import shutil
import tempfile


def _atomic_copy(source, target):
    with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as stream:
        temporary = Path(stream.name)
    try:
        shutil.copy2(source, temporary)
        os.replace(temporary, target)
    except BaseException:
        temporary.unlink(missing_ok=True)
        raise


class FileTransaction:
    def __init__(self, root, backup=None):
        self.root = root.resolve()
        self.persistent = backup is not None
        if self.persistent:
            if backup.parent.is_symlink() or not backup.resolve().is_relative_to(self.root):
                raise RuntimeError("备份目录必须位于安装目录内。")
            backup.mkdir(parents=True, mode=0o700)
            self.backup = backup
        else:
            self.backup = Path(tempfile.mkdtemp(dir=root, prefix=".cpa-rollback-"))
        self.changes = []

    def __enter__(self):
        return self

    def replace(self, source, target):
        resolved = target.resolve()
        if (target.is_symlink() or not resolved.is_relative_to(self.root)
                or resolved.is_relative_to(self.backup.resolve())):
            raise RuntimeError("安装目标无效或指向安装目录之外：" + str(target))
        target.parent.mkdir(parents=True, exist_ok=True)
        original = None
        if target.exists():
            original = self.backup / resolved.relative_to(self.root)
            original.parent.mkdir(parents=True, exist_ok=True)
            if original.exists():
                raise ValueError("安装包包含重复文件：" + str(target))
            shutil.copy2(target, original)
        _atomic_copy(source, target)
        self.changes.append((target, original))

    def __exit__(self, exc_type, error, trace):
        if error is not None:
            failures = []
            for target, original in reversed(self.changes):
                try:
                    if original is None:
                        target.unlink(missing_ok=True)
                    elif self.persistent:
                        _atomic_copy(original, target)
                    else:
                        os.replace(original, target)
                except OSError as failure:
                    failures.append(str(failure))
            if failures:
                raise RuntimeError(f"部分文件未能恢复，原文件保留在 {self.backup}：" + "；".join(failures)) from error
        if not self.persistent:
            shutil.rmtree(self.backup, ignore_errors=True)
