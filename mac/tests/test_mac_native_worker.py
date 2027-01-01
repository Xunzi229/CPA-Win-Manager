"""Native button dispatch tests; no user's apps or downloads are touched."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from cpa_mac import native_worker as worker
from cpa_mac.backends import github, release_selection, service, software
from cpa_mac.config import PROJECTS


class NativeWorkerTests(unittest.TestCase):
    def test_management_url_uses_current_config_and_refuses_stopped_services(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            request = self.project_request(root, "management_url")
            plus = root / "plus"
            plus.mkdir()
            (plus / "config.json").write_text('{"httpAddr":"[::1]:19317"}')
            with patch.object(service, "running_processes", return_value=[object()]), \
                 patch.object(service.socket, "create_connection") as connect:
                self.assertEqual(worker.execute(request, lambda event: None)["url"], "http://[::1]:19317/management.html")
                connect.assert_called_once_with(("::1", 19317), timeout=3)
            with patch.object(service, "running_processes", return_value=[]):
                with self.assertRaisesRegex(RuntimeError, "未运行"):
                    worker.execute(request, lambda event: None)
            with patch.object(service, "running_processes", return_value=[object()]), \
                 patch.object(service.socket, "create_connection", side_effect=ConnectionRefusedError):
                with self.assertRaisesRegex(RuntimeError, "尚未监听"):
                    worker.execute(request, lambda event: None)
            (plus / "config.json").write_text('{"httpAddr":"user@host/path:19317"}')
            with patch.object(service, "running_processes", return_value=[object()]):
                with self.assertRaisesRegex(RuntimeError, "监听地址"):
                    worker.execute(request, lambda event: None)

    def project_request(self, root, action):
        request = self.request(root)
        request.update(scope="project", action=action, key="plus", body={})
        request["config"].update(plus_directory=str(root / "plus"), cli_directory=str(root / "cli"))
        return request

    def test_saved_key_is_read_back_without_changing_service_credentials(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            request = self.project_request(root, "save_key")
            plus = root / "plus"
            plus.mkdir()
            database = plus / "data" / "usage.sqlite"
            database.parent.mkdir()
            database.write_bytes(b"fixture-credential-digest")
            request["body"] = {"key": "fixture-key"}
            events = []
            result = worker.execute(request, events.append)
            self.assertEqual(result["admin_key"], "fixture-key")
            self.assertEqual(database.read_bytes(), b"fixture-credential-digest")
            if sys.platform != "win32":
                self.assertEqual((plus / "manager-admin-key.txt").stat().st_mode & 0o777, 0o600)
            request["action"] = "read_key"
            self.assertEqual(worker.execute(request, events.append)["admin_key"], "fixture-key")
            self.assertNotIn("fixture-key", json.dumps(events))
            with patch.object(service, "reset_admin_key", return_value="fixture-reset-key") as mock_reset:
                request["action"] = "reset_key"
                res_reset = worker.execute(request, events.append)
                mock_reset.assert_called_once()
                self.assertEqual(res_reset["admin_key"], "fixture-reset-key")
                self.assertTrue(res_reset.get("reset"))

    def test_key_is_captured_from_native_service_log(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            request = self.project_request(root, "read_key")
            log = root / "plus" / "manager-service.log"
            log.parent.mkdir()
            log.write_text("2026/10/11 12:00:00 CPA Manager Plus admin key generated: fixture-generated\n")
            result = worker.execute(request, lambda event: None)
            self.assertEqual(result["admin_key"], "fixture-generated")
            self.assertEqual(service.find_admin_key(log.parent), "fixture-generated")

    def test_missing_key_and_read_errors_do_not_break_project_status(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            request = self.project_request(root, "read_key")
            result = worker.execute(request, lambda event: None)
            self.assertEqual(result["admin_key"], "")
            self.assertIn("摘要", result["admin_key_note"])
            with patch.object(service, "find_admin_key", side_effect=PermissionError("fixture")):
                result = worker.project_status(request["config"])
                self.assertEqual(result["plus"]["admin_key"], "")
                self.assertIn("PermissionError", result["plus"]["admin_key_note"])
                self.assertIn("cli", result)

    def request(self, root, action="check", mode="package"):
        return {"scope": "software", "action": action, "mode": mode, "source_root": str(root / "manager"),
                "body": {"id": "test", "force": True}, "config": {
                    "proxy_enabled": False, "proxy": "", "prerelease": False, "download_workers": 4,
                    "download_directory": str(root / "downloads"), "portable": [], "packages": [{
                        "id": "test", "name": "test", "repository": "example/test", "directory": str(root / "tool"),
                        "preserve": "config", "latest": "", "local": "1.0.0", "update": True}]}}

    def test_package_check_selects_mac_asset_and_emits_record(self):
        with tempfile.TemporaryDirectory() as folder:
            request = self.request(Path(folder))
            events = []
            release = {"repository": "https://github.com/example/test", "tag": "v2.0.0",
                       "assets": [{"name": "tool-windows-x64.exe"}, {"name": "tool-macos-arm64.dmg"}]}
            with patch.object(release_selection, "fetch_catalog", return_value=[release]), \
                 patch.object(worker, "host_architecture", return_value="arm64"):
                worker.execute(request, events.append)
            record = next(event for event in events if event["type"] == "record")
            self.assertEqual(record["mode"], "package")
            self.assertEqual(record["value"]["asset"], "tool-macos-arm64.dmg")
            self.assertTrue(record["value"]["update"])

    def test_batch_check_reports_completed_rows_including_failures(self):
        with tempfile.TemporaryDirectory() as folder:
            request = self.request(Path(folder))
            request["body"] = {"all": True, "force": True}
            packages = request["config"]["packages"]
            packages.append(dict(packages[0], id="failed", name="Failed", repository="example/failed"))
            release = {"repository": "https://github.com/example/test", "tag": "v2.0.0",
                       "assets": [{"name": "tool-macos-arm64.dmg"}]}
            events = []
            with patch.object(release_selection, "fetch_catalog", side_effect=[[release], RuntimeError("检查失败")]), \
                 patch.object(github, "fetch_latest", side_effect=RuntimeError("检查失败")), \
                 patch.object(worker, "host_architecture", return_value="arm64"):
                with self.assertRaisesRegex(RuntimeError, "部分操作失败"):
                    worker.execute(request, events.append)
            self.assertEqual([(event["type"], event["id"]) for event in events if "id" in event],
                             [("record", "test"), ("check_finished", "test"), ("check_finished", "failed")])

    def test_download_all_does_not_open_installers_and_single_install_does(self):
        with tempfile.TemporaryDirectory() as folder:
            request = self.request(Path(folder), "upgrade_all")
            request["config"]["packages"][0].update(latest="2.0.0", update=False)
            release = {"tag": "2.0.0", "assets": [{"name": "tool-macos.dmg"}]}
            with patch.object(github, "fetch_latest", return_value=release), patch.object(software, "install_package") as install:
                worker.execute(request, lambda event: None)
                self.assertFalse(install.call_args.kwargs["open_installer"])
                self.assertIsInstance(install.call_args.args[5], threading.Event)
                request["action"] = "install"
                worker.execute(request, lambda event: None)
                self.assertTrue(install.call_args.kwargs["open_installer"])

    def test_cleanup_preserves_untracked_modified_symlink_and_other_directory(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            download = root / "downloads"
            download.mkdir()
            entries = []
            for name in ["managed.dmg", "changed.dmg", "personal.dmg"]:
                path = download / name
                path.write_bytes(b"original")
                if name != "personal.dmg":
                    entries.append({"path": str(path), "sha256": github.file_sha256(path)})
            (download / "changed.dmg").write_bytes(b"modified")
            other = root / "other.dmg"
            other.write_bytes(b"original")
            link = download / "link.dmg"
            protected_paths = [other]
            try:
                link.symlink_to(other)
                protected_paths.append(link)
            except OSError as error:
                if getattr(error, "winerror", None) != 1314:
                    raise
            entries.extend({"path": str(path), "sha256": github.file_sha256(path)} for path in protected_paths)
            result = worker.clean_downloads(entries, download, lambda progress, line: None)
            self.assertEqual(result["deleted"], 1)
            for path in [*protected_paths, download / "changed.dmg", download / "personal.dmg"]:
                self.assertTrue(path.exists())

    def test_backup_cleanup_only_recognizes_manager_backup_names(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            request = self.request(root, "clear_backups", "portable")
            request["config"]["portable"] = request["config"]["packages"]
            target = root / "tool"
            target.mkdir()
            backup = target / (".install-backup-" + "a" * 32)
            backup.mkdir()
            unrelated = target / ".install-backup-personal"
            unrelated.mkdir()
            result = worker.execute(request, lambda event: None)
            self.assertEqual(result["deleted"], 1)
            self.assertTrue(unrelated.is_dir())

    def test_missing_download_entry_is_removed_without_inventing_deleted_count(self):
        with tempfile.TemporaryDirectory() as folder:
            path = str(Path(folder).resolve() / "missing.dmg")
            result = worker.clean_downloads([{"path": path, "sha256": "none"}], folder, lambda *args: None)
            self.assertEqual(result["deleted"], 0)
            self.assertEqual(result["removed_paths"], [path])

    def test_dangerous_paths_and_attachments_rejected(self):
        for directory in ["", "/", str(Path.home()), "relative"]:
            with self.assertRaises(ValueError):
                worker.safe_root(directory, "/tmp/manager")
        for name in ["", "../test.dmg", "/tmp/test.dmg", "..", "bad\\test.dmg"]:
            with self.assertRaises(ValueError):
                worker.asset_path("/tmp/downloads", name)
        with self.assertRaises(ValueError):
            worker.trash_app({"installed_dir": "/System/Applications/Calculator.app"}, "/tmp/manager")

    def test_package_download_only_mode_writes_file_and_registers_it(self):
        with tempfile.TemporaryDirectory() as folder:
            events = []
            def download(release, asset, path, *args, **kwargs):
                Path(path).write_bytes(b"download")
            with patch.object(github, "expected_sha256", return_value=None), patch.object(github, "download_verified", side_effect=download), patch.object(subprocess, "run") as opened:
                path = software.install_package({"assets": []}, {"name": "test.dmg", "size": 8}, folder, "", lambda *args: None,
                                                open_installer=False, downloaded=events.append)
                self.assertEqual(path.read_bytes(), b"download")
                self.assertEqual(events, [path])
                opened.assert_not_called()

    def test_package_install_reuses_local_file_without_checksum(self):
        for suffix in ("dmg", "pkg"):
            for size in (None, 0, 7, 8):
                with self.subTest(suffix=suffix, size=size), tempfile.TemporaryDirectory() as folder:
                    path = Path(folder).resolve() / f"test-1.0.0.{suffix}"
                    path.write_bytes(b"download")
                    messages = []
                    with patch.object(github, "download", side_effect=AssertionError("不应重新下载")) as download, \
                         patch.object(software, "install_dmg_app") as install, \
                         patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 0)) as opened:
                        result = software.install_package(
                            {"assets": []}, {"name": path.name, "size": size}, folder, "",
                            lambda progress, line: messages.append(line))
                    self.assertEqual(result, path)
                    self.assertEqual(path.read_bytes(), b"download")
                    self.assertIn("已复用下载目录中的安装包。", messages)
                    download.assert_not_called()
                    if suffix == "dmg":
                        install.assert_called_once_with(path, target_dir=Path.home() / "Applications", report=unittest.mock.ANY)
                        opened.assert_not_called()
                    else:
                        opened.assert_called_once_with(["open", str(path)], capture_output=True, text=True, timeout=30)
                        install.assert_not_called()

    def test_package_downloads_missing_empty_or_checksum_mismatched_file(self):
        for content in (None, b"", b"incorrect"):
            with self.subTest(content=content), tempfile.TemporaryDirectory() as folder:
                path = Path(folder).resolve() / "test-1.0.0.dmg"
                if content is not None:
                    path.write_bytes(content)
                payload = Path(folder) / "payload"
                payload.write_bytes(b"download")
                digest = github.file_sha256(payload)
                asset = {"name": path.name, "url": "https://example.test/test.dmg"}
                if content == b"incorrect":
                    asset["digest"] = "sha256:" + digest

                def download(url, destination, *args, **kwargs):
                    Path(destination).write_bytes(payload.read_bytes())
                    return github.file_sha256(Path(destination))

                with patch.object(github, "download", side_effect=download) as fetch:
                    result = software.install_package(
                        {"assets": []}, asset, folder, "", lambda *args: None, open_installer=False)
                fetch.assert_called_once()
                self.assertEqual(result, path)
                self.assertEqual(path.read_bytes(), b"download")

    def test_package_reuses_local_file_with_matching_checksum(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder).resolve() / "test-1.0.0.dmg"
            path.write_bytes(b"download")
            asset = {"name": path.name, "digest": "sha256:" + github.file_sha256(path)}
            with patch.object(github, "download", side_effect=AssertionError("不应重新下载")) as download:
                result = software.install_package(
                    {"assets": []}, asset, folder, "", lambda *args: None, open_installer=False)
            self.assertEqual(result, path)
            download.assert_not_called()

    def test_cancelled_task_never_downloads(self):
        with tempfile.TemporaryDirectory() as folder:
            cancel = threading.Event()
            cancel.set()
            with patch.object(github, "fetch_latest") as fetch:
                with self.assertRaisesRegex(RuntimeError, "取消"):
                    worker.execute(self.request(Path(folder)), lambda event: None, cancel)
                fetch.assert_not_called()

    def test_plus_version_pattern_without_capture_group(self):
        with tempfile.TemporaryDirectory() as folder:
            (Path(folder) / PROJECTS["plus"]["binary"]).touch()
            with patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 0, "version v1.5.14", "")):
                self.assertEqual(service.local_version(folder, PROJECTS["plus"]), "v1.5.14")

    def test_package_check_supports_mac_zip_but_rejects_windows_zip(self):
        assets = [{"name": "tool-windows-arm64.zip"}, {"name": "tool-macos-arm64.zip"}]
        self.assertEqual(github.recommend(assets, "package", "arm64")["name"], "tool-macos-arm64.zip")
        self.assertIsNone(github.recommend(assets[:1], "package", "arm64"))
        self.assertEqual(github.recommend([{"name": "AltTab-10.0.0.zip"}], "package", "arm64")["name"], "AltTab-10.0.0.zip")

    def test_release_web_fallback_uses_html_accept_header_and_same_proxy(self):
        html = '<section><a href="/renamed/tool/releases/tag/v2.0.0%2B1">release</a></section>'
        final_url = "https://github.com/renamed/tool/releases"
        with patch.object(github, "network") as network, patch.object(github, "read_text", return_value=(html, final_url)), \
             patch.object(github, "scrape_expanded_assets", return_value=[{"name": "tool-macos.dmg"}]):
            release = github.scrape_latest_release("example/tool", "http://localhost:7890")
            network.assert_called_once_with("http://localhost:7890", accept="text/html")
            self.assertEqual(release["repository"], "https://github.com/renamed/tool")
            self.assertEqual(release["tag"], "v2.0.0+1")

    def test_cli_brew_actions_and_missing_brew_handling(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            req = self.project_request(root, "install")
            req["key"] = "cli"

            # 1. 缺少 Homebrew 时给出明确提示
            with patch.object(service, "find_brew_executable", return_value=None):
                with self.assertRaisesRegex(ValueError, "未检测到 Homebrew"):
                    worker.execute(req, lambda event: None)

            # 2. 缺少 Homebrew 时控制命令同样报错
            req["action"] = "start"
            with patch.object(service, "find_brew_executable", return_value=None):
                with self.assertRaisesRegex(ValueError, "未检测到 Homebrew"):
                    worker.execute(req, lambda event: None)

            # 3. 已是 GitHub 最新版时不下载、不改动 Homebrew 程序
            req["action"] = "update"
            events = []
            (root / "opt" / "cliproxyapi" / "bin").mkdir(parents=True)
            with patch.object(service, "find_brew_executable", return_value="/opt/homebrew/bin/brew"), \
                 patch.object(service, "get_brew_prefix", return_value=str(root)), \
                 patch.object(github, "download_verified") as download, \
                 patch.object(github, "fetch_latest", return_value={"tag": "v8.0.22", "assets": []}), \
                 patch.object(service, "cliproxyapi_local_version", return_value="v8.0.22"), \
                 patch.object(service, "cliproxyapi_service_status", return_value=("运行中（PID 1234）", True)):
                worker.execute(req, events.append)
                download.assert_not_called()
                project_events = [e for e in events if e.get("type") == "project"]
                self.assertTrue(project_events)
                self.assertEqual(project_events[0]["value"]["local"], "v8.0.22")

            # 4. project_status 正确反映 brew_missing 状态
            with patch.object(service, "find_brew_executable", return_value=None), \
                 patch.object(service, "is_cliproxyapi_installed", return_value=False):
                status = worker.project_status(req["config"])
                self.assertTrue(status["cli"]["brew_missing"])
                self.assertEqual(status["cli"]["service"], "未安装")

    @unittest.skipIf(sys.platform == "win32", "requires Unix shell, symlinks and flock")
    def test_cli_update_replaces_homebrew_binary_with_github_release(self):
        import tarfile
        with tempfile.TemporaryDirectory() as folder:
            prefix = Path(folder)
            cellar_bin = prefix / "Cellar" / "cliproxyapi" / "8.0.30" / "bin"
            cellar_bin.mkdir(parents=True)
            (cellar_bin / "cliproxyapi").write_bytes(b"\xcf\xfa\xed\xfe brew binary")
            (cellar_bin / "cliproxyapi-8.0.33").write_text("old")
            (prefix / "opt").mkdir()
            (prefix / "opt" / "cliproxyapi").symlink_to(cellar_bin.parent)
            asset = {"name": "CLIProxyAPI_8.0.40_darwin_aarch64.tar.gz", "url": "https://example.test/cli.tar.gz"}
            release = {"tag": "v8.0.40", "assets": [asset]}

            def download(_release, _asset, destination, *_args, **_kwargs):
                program = prefix / "cli-proxy-api"
                program.write_text('#!/bin/sh\necho "CLIProxyAPI Version: 8.0.40, Commit: test"\n')
                program.chmod(0o755)
                with tarfile.open(destination, "w:gz") as archive:
                    archive.add(program, arcname="cli-proxy-api")

            with patch.object(service, "find_brew_executable", return_value="/opt/homebrew/bin/brew"), \
                 patch.object(service, "get_brew_prefix", return_value=str(prefix)), \
                 patch.object(service, "cliproxyapi_local_version", return_value="8.0.33"), \
                 patch.object(github, "fetch_latest", return_value=release), \
                 patch.object(github, "download_verified", side_effect=download), \
                 patch.object(service, "cliproxyapi_service_status", return_value=("运行中（PID 1）", True)), \
                 patch.object(service, "control_cliproxyapi_brew") as control:
                tag = service.update_cliproxyapi_github(PROJECTS["cli"], "", "arm64", lambda *_: None)
            self.assertEqual(tag, "v8.0.40")
            target = cellar_bin.resolve() / "cliproxyapi-8.0.40"
            self.assertTrue(target.is_file())
            wrapper = (cellar_bin / "cliproxyapi").read_text()
            self.assertIn(f'exec "{target}" -config "{prefix / "etc" / "cliproxyapi.conf"}"', wrapper)
            self.assertEqual((cellar_bin / "cliproxyapi-brew").read_bytes(), b"\xcf\xfa\xed\xfe brew binary")
            self.assertFalse((cellar_bin / "cliproxyapi-8.0.33").exists())
            control.assert_called_once_with("restart", unittest.mock.ANY)

    def test_unknown_action_and_missing_record_do_not_report_success(self):
        with tempfile.TemporaryDirectory() as folder:
            request = self.request(Path(folder), "unknown")
            with self.assertRaisesRegex(ValueError, "不支持"):
                worker.execute(request, lambda event: None)
            request["body"]["id"] = "missing"
            with self.assertRaisesRegex(ValueError, "记录"):
                worker.execute(request, lambda event: None)

    def test_persistent_worker_handles_multiple_requests_and_brew_conf(self):
        import io
        request = {"scope": "system", "action": "version", "source_root": "/tmp",
                   "config": {"proxy_enabled": False, "prerelease": False, "download_workers": 4}}
        fake_in = io.StringIO((json.dumps(request) + "\n") * 2)
        fake_out = io.StringIO()
        with patch.object(sys, "argv", ["cpa-native-worker", "--persistent"]), \
             patch.object(sys, "stdin", fake_in), \
             patch.object(sys, "stdout", fake_out):
            worker.main()
        lines = [json.loads(line) for line in fake_out.getvalue().strip().splitlines()]
        self.assertEqual(lines, [{"type": "done", "result": {"version": worker.SOURCE_VERSION}}] * 2)

        with self.assertRaises(ValueError):
            software.install_dmg_to_applications("/tmp", "../evil.dmg")

        with tempfile.TemporaryDirectory() as folder:
            prefix = Path(folder)
            etc = prefix / "etc"
            etc.mkdir()
            (etc / "cliproxyapi.conf").write_text("server:\n  host: 127.0.0.1\n  port: 9317\n", encoding="utf-8")
            with patch.object(service, "cliproxyapi_paths", return_value=(etc / "cliproxyapi.conf", prefix / "missing.yaml")), \
                 patch.object(service, "is_brew_installed", return_value=True), \
                 patch.object(service, "is_cliproxyapi_installed", return_value=False), \
                 patch.object(service, "cliproxyapi_service_status", return_value=("未安装", False)), \
                 patch.object(service, "cliproxyapi_local_version", return_value=""), \
                 patch.object(service, "cliproxyapi_port_conflict", return_value=None):
                status = worker.project_status({"plus_directory": str(prefix / "plus")})
            self.assertEqual(status["cli"]["endpoint"], "http://127.0.0.1:9317/management.html")


if __name__ == "__main__":
    unittest.main()
