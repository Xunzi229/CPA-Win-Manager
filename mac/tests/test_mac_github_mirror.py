"""Mirror settings survive storage and reach both Mac business entry points."""
import json
from pathlib import Path
import sys
import unittest
import urllib.error
import tempfile
import hashlib
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from cpa_mac import native_worker
from cpa_mac.backends import github


class MacGitHubMirrorTests(unittest.TestCase):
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
