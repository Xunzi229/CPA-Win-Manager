"""File and lifecycle regressions using temporary, disposable fixtures."""
from contextlib import ExitStack, nullcontext
import io
import json
import os
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from cpa_mac import native_worker
from cpa_mac.backends import manager_update as updater, service, software
from cpa_mac.config import PROJECTS
from cpa_mac.core.file_transaction import FileTransaction
from cpa_mac.core.tasks import Cancelled, TaskControl, failure_event


class TaskTests(unittest.TestCase):
    def test_pause_resume_cancel_and_commit(self):
        events = []
        control = TaskControl(events.append)
        for command in ("resume", "cancel"):
            control.command("pause")
            started = threading.Event()
            result = []
            def read():
                started.set()
                result.append(control.is_set())
            thread = threading.Thread(target=read, daemon=True)
            thread.start()
            self.assertTrue(started.wait(1))
            self.assertTrue(thread.is_alive())
            control.command(command)
            thread.join(1)
            self.assertEqual(result, [command == "cancel"])
        with self.assertRaises(Cancelled):
            control.begin_commit()
        self.assertFalse(events)
        control = TaskControl(events.append)
        control.begin_commit()
        control.command("cancel")
        self.assertFalse(control.is_set())
        control.finish_item()
        self.assertTrue(control.is_set())
        self.assertEqual([event["active"] for event in events], [True, False])

    def test_worker_errors_have_categories(self):
        for error, kind in [(TimeoutError(), "超时"), (PermissionError(), "权限"),
                            (Cancelled(), "取消"), (ValueError(), "校验"), (ConnectionError(), "网络")]:
            self.assertEqual(failure_event(error)["category"], kind)
        with patch.object(sys, "stdin", io.StringIO("{}\n")), patch.object(sys, "stdout", io.StringIO()) as output:
            native_worker.main()
            self.assertEqual(json.loads(output.getvalue())["type"], "done")

    def test_rollback_restores_overwritten_and_new_files(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            original = root / "tool"
            original.write_bytes(b"before")
            payload = root / "payload"
            payload.write_bytes(b"after")
            with self.assertRaisesRegex(RuntimeError, "simulated"):
                with FileTransaction(root) as change:
                    change.replace(payload, original)
                    change.replace(payload, root / "created")
                    self.assertEqual(original.read_bytes(), b"after")
                    raise RuntimeError("simulated")
            self.assertEqual(original.read_bytes(), b"before")
            self.assertFalse((root / "created").exists())
            self.assertFalse(list(root.glob(".cpa-rollback-*")))

    def test_failed_project_install_recovers_files_and_keeps_backup(self):
        with tempfile.TemporaryDirectory() as folder:
            root, stage = Path(folder) / "project", Path(folder) / "stage"
            root.mkdir()
            stage.mkdir()
            spec = PROJECTS["plus"]
            binary = root / spec["binary"]
            binary.write_bytes(b"old")
            (stage / spec["binary"]).write_bytes(b"new")
            (stage / "asset").write_bytes(b"asset")
            (stage / "CONFIG.JSON").write_bytes(b"unexpected")
            (root / "config.json").write_bytes(b"private")
            with patch.object(service, "remove_quarantine", side_effect=OSError("simulated")):
                with self.assertRaisesRegex(OSError, "simulated"):
                    service.apply_payload(stage, root, spec, lambda *_: None)
            self.assertEqual(binary.read_bytes(), b"old")
            self.assertEqual((root / "config.json").read_bytes(), b"private")
            self.assertFalse((root / "asset").exists())
            backup, = service.backup_directories(root)
            self.assertEqual((backup / spec["binary"]).read_bytes(), b"old")
            self.assertFalse((backup / "CONFIG.JSON").exists())

    def test_partial_copy_never_overwrites_live_file(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            target, payload = root / "binary", root / "payload"
            target.write_bytes(b"old")
            payload.write_bytes(b"new")
            import shutil
            copy = shutil.copy2
            def fail(source, destination):
                if source == payload:
                    destination.write_bytes(b"partial")
                    self.assertEqual(target.read_bytes(), b"old")
                    raise OSError("disk full")
                return copy(source, destination)
            with patch.object(shutil, "copy2", side_effect=fail):
                with self.assertRaisesRegex(OSError, "disk full"):
                    with FileTransaction(root) as transaction:
                        transaction.replace(payload, target)
            self.assertEqual(target.read_bytes(), b"old")
            self.assertEqual(set(root.iterdir()), {target, payload})

    def test_brew_restart_failure_recovers_launcher_and_version(self):
        with tempfile.TemporaryDirectory() as folder, ExitStack() as stack:
            root = Path(folder)
            binaries = root / "opt/cliproxyapi/bin"
            binaries.mkdir(parents=True)
            wrapper = binaries / "cliproxyapi"
            wrapper.write_bytes(b"brew")
            (binaries / "cliproxyapi-1.2.3").write_bytes(b"existing")
            (binaries / "cliproxyapi-notes").write_bytes(b"keep")
            stage = root / "stage"
            stage.mkdir()
            (stage / PROJECTS["cli"]["binary"]).write_bytes(b"new")
            release = {"tag": "v1.2.3", "assets": [{"name": "CLIProxyAPI_1.2.3_darwin_aarch64.tar.gz"}]}
            stack.enter_context(patch.object(service.github, "fetch_latest", return_value=release))
            stack.enter_context(patch.object(service.github, "download_verified"))
            stack.enter_context(patch.object(service, "file_lock", return_value=nullcontext()))
            stack.enter_context(patch.object(service, "get_brew_prefix", return_value=str(root)))
            stack.enter_context(patch.object(service, "find_brew_executable", return_value="brew"))
            stack.enter_context(patch.object(service, "extract_archive", return_value=stage))
            stack.enter_context(patch.object(service, "remove_quarantine"))
            stack.enter_context(patch.object(service, "cliproxyapi_local_version", return_value="1.2.2"))
            stack.enter_context(patch.object(service, "cliproxyapi_service_status", return_value=("running", True)))
            restart = stack.enter_context(patch.object(service, "control_cliproxyapi_brew", side_effect=RuntimeError("restart failed")))
            result = subprocess.CompletedProcess([], 0, "CLIProxyAPI Version: 1.2.3, Commit: test", "")
            stack.enter_context(patch.object(subprocess, "run", return_value=result))
            def update():
                return service.update_cliproxyapi_github(PROJECTS["cli"], "", "arm64", lambda *_: None)
            with self.assertRaisesRegex(RuntimeError, "restart failed"):
                update()
            self.assertEqual(wrapper.read_bytes(), b"brew")
            self.assertEqual((binaries / "cliproxyapi-1.2.3").read_bytes(), b"existing")
            self.assertFalse((binaries / "cliproxyapi-brew").exists())
            restart.side_effect = None
            self.assertEqual(update(), "v1.2.3")
            self.assertEqual((binaries / "cliproxyapi-notes").read_bytes(), b"keep")
            self.assertEqual((binaries / "cliproxyapi-brew").read_bytes(), b"brew")
            self.assertEqual((binaries / "cliproxyapi-1.2.3").read_bytes(), b"new")

    def test_cancel_before_package_commit_leaves_existing_file(self):
        with tempfile.TemporaryDirectory() as folder:
            target = Path(folder) / "file.dmg"
            target.write_bytes(b"old")
            control = TaskControl(lambda event: None)
            def download(release, asset, temporary, *args, **kwargs):
                temporary.write_bytes(b"new")
                control.command("cancel")
            with patch.object(software.github, "expected_sha256", return_value="a" * 64), \
                 patch.object(software.github, "download_verified", side_effect=download), \
                 patch.object(software, "install_dmg_app") as launch:
                with self.assertRaises(Cancelled):
                    software.install_package({}, {"name": target.name}, folder, "", lambda *_: None, control)
                launch.assert_not_called()
                self.assertEqual(target.read_bytes(), b"old")
                self.assertEqual(list(Path(folder).iterdir()), [target])


class UpdateTests(unittest.TestCase):
    def test_release_requires_exact_architecture_and_tag(self):
        release = {"tag": "v2.1.0", "assets": [
            {"name": f"OpenShelf-v2.1.0-darwin-{arch}.zip"} for arch in ("arm64", "x86_64")]}
        self.assertIs(updater.select_package(release, "amd64"), release["assets"][1])
        self.assertIs(updater.select_package(release, "arm64"), release["assets"][0])
        release["assets"].append(release["assets"][0])
        with self.assertRaises(ValueError):
            updater.select_package(release, "arm64")
        release["tag"] = "v2.2.0"
        with self.assertRaises(ValueError):
            updater.select_package(release, "amd64")

    def test_rejects_unsafe_zip_and_mismatched_bundle(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            archive = root / "manager.zip"
            with zipfile.ZipFile(archive, "w") as package:
                package.writestr(updater.BUNDLE + "/Contents/Info.plist", b"plist")
                package.writestr("../outside", b"outside")
            with self.assertRaises(ValueError):
                updater.validate_archive(archive)
            (root / "Contents").mkdir()
            (root / "Contents/Info.plist").write_bytes(plistlib.dumps({"CFBundleIdentifier": "other"}))
            with self.assertRaises(ValueError):
                updater.verify_bundle(root, "2.1.0", "arm64")

    def test_verified_update_handoff_and_cancel(self):
        with tempfile.TemporaryDirectory() as folder, ExitStack() as stack:
            current = Path(folder) / "CPA Mac Manager.app"  # installs from before the rename keep their path
            current.mkdir()
            request = {"config": {"download_workers": 4, "prerelease": False},
                       "body": {"version": "2.1.0", "pid": 123}, "source_root": str(current)}
            release = {"tag": "v2.1.0", "assets": [{"name": "OpenShelf-v2.1.0-darwin-arm64.zip"}]}
            stack.enter_context(patch.object(sys, "platform", "darwin"))
            stack.enter_context(patch.object(sys, "executable", str(current / "Contents/Resources/cpa-native-worker")))
            stack.enter_context(patch.object(updater, "SOURCE_VERSION", "1.0.0"))
            stack.enter_context(patch.object(updater, "host_architecture", return_value="arm64"))
            stack.enter_context(patch.object(updater, "file_lock", side_effect=lambda _: nullcontext()))
            stack.enter_context(patch.object(updater.github, "fetch_latest", return_value=release))
            stack.enter_context(patch.object(updater.github, "network"))
            digest = stack.enter_context(patch.object(updater.github, "expected_sha256", return_value=None))
            download = stack.enter_context(patch.object(updater.github, "download_verified"))
            stack.enter_context(patch.object(updater, "validate_archive"))
            stack.enter_context(patch.object(subprocess, "run"))
            verify = stack.enter_context(patch.object(updater, "verify_bundle"))
            swap = stack.enter_context(patch.object(updater, "swap_bundles"))
            reopen = stack.enter_context(patch.object(updater, "relaunch"))
            events = []
            control = TaskControl(events.append)

            def install():
                updater.install(request, "", control, events.append, lambda *_: None, None)

            with self.assertRaisesRegex(ValueError, "SHA256"):
                install()
            download.assert_not_called()
            digest.return_value = "b" * 64
            verify.side_effect = lambda *_: control.command("cancel")
            with self.assertRaises(Cancelled):
                install()
            swap.assert_not_called()
            reopen.assert_not_called()
            control = TaskControl(events.append)
            verify.side_effect = None
            install()
            self.assertEqual(download.call_args.kwargs["expected_digest"], digest.return_value)
            swap.assert_called_once()
            reopen.assert_called_once()
            self.assertEqual(events, [{"type": "commit", "active": True}, {"type": "done", "result": {"restart": True}}])
            self.assertEqual(list(Path(folder).iterdir()), [current])

    def test_open_failure_restores_old_bundle(self):
        with patch.object(os, "kill", side_effect=ProcessLookupError), \
             patch.object(updater, "swap_bundles") as swap, \
             patch.object(subprocess, "run", side_effect=[OSError("open failed"), None]) as launch:
            with self.assertRaisesRegex(OSError, "open failed"):
                updater.relaunch("current", "staged", 123)
            swap.assert_called_once_with("current", "staged")
            self.assertEqual(launch.call_count, 2)

    @unittest.skipUnless(sys.platform == "darwin", "requires macOS renamex_np")
    def test_real_atomic_bundle_swap(self):
        with tempfile.TemporaryDirectory() as folder:
            current, staged = Path(folder) / "old.app", Path(folder) / "new.app"
            for bundle in (current, staged):
                bundle.mkdir()
                (bundle / "version").write_text(bundle.name)
            updater.swap_bundles(current, staged)
            self.assertEqual((current / "version").read_text(), "new.app")
            self.assertEqual((staged / "version").read_text(), "old.app")
