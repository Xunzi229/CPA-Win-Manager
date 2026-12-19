"""Mirror settings survive storage and reach both Mac business entry points."""
import json
from pathlib import Path
import sys
import unittest
import urllib.error
import urllib.request
import tempfile
import hashlib
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from cpa_mac import native_worker
from cpa_mac.backends import github
from cpa_mac.core import github_mirror
from cpa_mac.core.tasks import failure_event


class MacGitHubMirrorTests(unittest.TestCase):
    def test_network_logs_hide_credentials_and_signed_urls_without_changing_requests(self):
        lines = []
        proxy = "testuser:testpass@proxy.example:7890"
        url = "https://github.com/o/r/releases/download/v1/a.zip?signature=privatevalue#privatefragment"
        route = github_mirror.logged_route(
            github_mirror.NetworkRoute(proxy, "https://mirror.example/", True),
            lambda _, line: lines.append(line))
        self.assertEqual(str(route), proxy)
        request = urllib.request.Request(url, headers={"Range": "bytes=0-99"})
        github_mirror.GitHubMirrorHandler(route.github_mirror).https_request(request)
        handler = github_mirror.NetworkLogHandler("http://" + proxy, True, route.report)
        with patch("urllib.request.proxy_bypass", return_value=False):
            handler.https_request(request)
        self.assertEqual(request.full_url, route.github_mirror + url)
        handler.https_response(request, Mock(code=206, headers={"Content-Range": "bytes 0-99/200"}))

        redirect = "https://testuser:testpass@cdn.example/a.zip?token=privatevalue"
        error = urllib.error.HTTPError(redirect, 403, "Forbidden", {}, None)
        opener = github_mirror.NetworkLogOpener(Mock(open=Mock(side_effect=error)), route.report)
        with self.assertRaises(urllib.error.HTTPError):
            opener.open(request)
        self.assertEqual(error.geturl(), redirect)
        text = "\n".join(lines)
        for hidden in ("testuser", "testpass", "privatevalue", "privatefragment"):
            self.assertNotIn(hidden, text)
        for visible in ("proxy.example:7890", "mirror.example/", "cdn.example/a.zip", "bytes=0-99", "HTTP 206", "HTTP 403"):
            self.assertIn(visible, text)

    def test_fallback_and_worker_errors_redact_embedded_urls(self):
        lines = []
        url = "https://user:privatepass@cdn.example/file?key=privatevalue"

        @github_mirror.download_fallback
        def download(proxy, report):
            if proxy.github_mirror:
                raise urllib.error.URLError("连接失败 " + url)
            raise urllib.error.URLError("重试失败 " + url)

        with self.assertRaises(RuntimeError) as caught:
            download(github_mirror.NetworkRoute("", "https://mirror.example/"), lambda _, line: lines.append(line))
        event = failure_event(caught.exception)
        self.assertEqual(event["category"], "网络")
        self.assertIn("回退", event["error"])
        for message in [*lines, event["error"]]:
            self.assertNotIn("privatepass", message)
            self.assertNotIn("privatevalue", message)

    def test_worker_progress_and_errors_hide_proxy_without_scheme(self):
        proxy = "testuser:testpass@[::1]:7890"
        events = []
        request = {"scope": "system", "action": "manager_update", "source_root": ".",
                   "config": {"proxy_enabled": True, "proxy": proxy, "prerelease": False, "download_workers": 1}}

        def check(route, *args):
            self.assertEqual(str(route), proxy)
            route.report(None, "连接失败 " + proxy)
            raise ConnectionError("代理异常 " + proxy)

        with patch.object(native_worker.manager_update, "check", side_effect=check):
            with self.assertRaises(ConnectionError) as caught:
                native_worker.execute(request, events.append)
        events.append(failure_event(caught.exception))
        for event in events:
            text = event.get("line") or event["error"]
            self.assertNotIn("testuser", text)
            self.assertNotIn("testpass", text)
            self.assertIn("[::1]:7890", text)

    def test_verified_download_preserves_mirror_http_error_for_official_fallback(self):
        from cpa_mac.core.github_mirror import NetworkRoute
        data = b"verified fixture"
        digest = hashlib.sha256(data).hexdigest()
        calls = []

        def stream(route, url, destination, report, cancel, on_transfer=None):
            calls.append(route)
            if route.github_mirror:
                raise urllib.error.HTTPError(route.github_mirror + url, 403, "Forbidden", {}, None)
            destination.write_bytes(data)
            return digest

        asset = {"name": "app.zip", "url": "https://github.com/o/r/releases/download/v1/app.zip", "digest": "sha256:" + digest}
        with tempfile.TemporaryDirectory() as folder, \
             patch.object(github, "network", side_effect=lambda route, **_: route), \
             patch.object(github, "_download_stream", side_effect=stream):
            actual = github.download_verified({"assets": [asset]}, asset, Path(folder) / "app.zip",
                         NetworkRoute("http://127.0.0.1:7890", "https://mirror.example/"), lambda *_: None, workers=1)
        self.assertEqual(actual, digest)
        self.assertGreaterEqual(len(calls), 2)
        self.assertTrue(calls[0].github_mirror)
        self.assertEqual(calls[-1].github_mirror, "")
        self.assertEqual(calls[1], "http://127.0.0.1:7890")

    def test_native_worker_captures_mirror_with_http_proxy_disabled(self):
        request = {"config": {"proxy_enabled": False, "proxy": "", "github_mirror": "https://ghfast.top/",
                              "prerelease": False, "download_workers": 4},
                   "scope": "system", "action": "manager_update", "source_root": "."}
        with patch.object(github, "fetch_latest", return_value={"tag": "v1.5.20"}) as latest:
            native_worker.execute(request, lambda _: None)
        route = latest.call_args.args[1]
        self.assertEqual(route, "")
        self.assertEqual(route.github_mirror, "https://ghfast.top/")

    def test_verified_download_falls_back_on_mirror_connection_error(self):
        from cpa_mac.core.github_mirror import NetworkRoute
        data = b"fallback fixture"
        digest = hashlib.sha256(data).hexdigest()
        calls = []

        def stream(route, url, destination, report, cancel, on_transfer=None):
            calls.append(route)
            if route.github_mirror:
                raise urllib.error.URLError("timed out")
            destination.write_bytes(data)
            return digest

        asset = {"name": "app.zip", "url": "https://github.com/o/r/releases/download/v1/app.zip", "digest": digest}
        with tempfile.TemporaryDirectory() as folder, \
             patch.object(github, "network", side_effect=lambda route, **_: route), \
             patch.object(github, "_download_stream", side_effect=stream):
            actual = github.download_verified({"assets": [asset]}, asset, Path(folder) / "app.zip",
                         NetworkRoute("", "https://mirror.example/"), lambda *_: None, workers=1)
        self.assertEqual(actual, digest)
        self.assertGreaterEqual(len(calls), 2)
        self.assertTrue(calls[0].github_mirror)
        self.assertEqual(calls[-1].github_mirror, "")

    def test_expected_sha256_accepts_bare_hex_and_bsd_checksum_without_wrong_file_match(self):
        bare_asset = {"name": "a.dmg", "digest": "a" * 64}
        self.assertEqual(github.expected_sha256({"assets": []}, bare_asset, None), "a" * 64)
        bsd_text = "SHA256 (other.dmg) = " + ("b" * 64) + "\nSHA256 (a.dmg) = " + ("c" * 64) + "\n"
        rel = {"assets": [{"name": "checksums.txt", "url": "https://example.test/checksums.txt"}]}
        with patch.object(github, "read_text", return_value=bsd_text):
            self.assertEqual(github.expected_sha256(rel, {"name": "a.dmg"}, None), "c" * 64)
        wrong_only = "SHA256 (other.dmg) = " + ("b" * 64) + "\n"
        with patch.object(github, "read_text", return_value=wrong_only):
            with self.assertRaisesRegex(RuntimeError, "缺少所选附件"):
                github.expected_sha256(rel, {"name": "a.dmg"}, None)
