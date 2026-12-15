# -*- coding: utf-8 -*-
from __future__ import annotations

import hashlib
import hmac
import json
import shutil
import socket
import subprocess
import tempfile
import time
import unittest
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
UPDATE_PHP = ROOT / "server" / "remote-station" / "update.php"
TOKEN = "test-bearer-token"
SECRET = "test-hmac-secret"

LIB_STUB = r'''<?php
declare(strict_types=1);
const CX_DATA_DIR = __DIR__ . '/data';
function cx_boot(): void {}
function cx_load_config(): array {
    return json_decode(file_get_contents(CX_DATA_DIR . '/config.json'), true);
}
function cx_read_store(string $path, bool $strict = false): ?array {
    return json_decode(file_get_contents($path), true);
}
function cx_header(string $name): string {
    return $_SERVER['HTTP_AUTHORIZATION'] ?? '';
}
function cx_device_name_ok(string $name): bool {
    return $name !== '' && preg_match('/^[\p{Han}\p{L}\p{N}][\p{Han}\p{L}\p{N} \-_.()（）]*$/u', $name) === 1;
}
function cx_log_request(string $action, int $status, string $note = ''): void {}
'''


def free_port():
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


class UpdateEndpointSourceTests(unittest.TestCase):
    def test_hmac_is_computed_from_exact_echoed_json_body(self):
        source = UPDATE_PHP.read_text(encoding="utf-8")
        self.assertIn("$body = json_encode($data, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);", source)
        self.assertIn("hash_hmac('sha256', $body, $hmac)", source)
        self.assertLess(source.index("hash_hmac('sha256', $body, $hmac)"), source.rindex("echo $body;"))
        self.assertNotIn("$_GET['token']", source)


@unittest.skipUnless(shutil.which("php"), "PHP runtime unavailable; source-byte contract test still runs")
class UpdateEndpointIntegrationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        cls.station = Path(cls.temp.name) / "remote-station"
        cls.data = cls.station / "data"
        cls.data.mkdir(parents=True)
        shutil.copyfile(UPDATE_PHP, cls.station / "update.php")
        (cls.station / "lib.php").write_text(LIB_STUB, encoding="utf-8")
        cls.write_config(SECRET)
        cls.channel()
        cls.port = free_port()
        cls.base = "http://127.0.0.1:%d" % cls.port
        cls.proc = subprocess.Popen(
            ["php", "-S", "127.0.0.1:%d" % cls.port, "-t", cls.station.name],
            cwd=str(cls.station.parent),
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        for _ in range(50):
            try:
                cls.request(current="1.0.0.21")
                return
            except OSError:
                time.sleep(0.1)
        cls.proc.terminate()
        raise RuntimeError("PHP test server did not start")

    @classmethod
    def tearDownClass(cls):
        cls.proc.terminate()
        try:
            cls.proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            cls.proc.kill()
        cls.temp.cleanup()

    @classmethod
    def write_config(cls, secret):
        (cls.data / "config.json").write_text(json.dumps({
            "api_token": TOKEN,
            "hmac_secret": secret,
        }), encoding="utf-8")

    @staticmethod
    def release(version, cohort="all"):
        return {
            "version": version,
            "downloadPath": "/remote/downloads/classexland/%s/ClassExland.cipx" % version,
            "downloadUrl": "https://example.com/remote/downloads/classexland/%s/ClassExland.cipx" % version,
            "sha256": hashlib.sha256(version.encode("utf-8")).hexdigest(),
            "size": 100,
            "releaseUrl": "https://example.com/releases/%s" % version,
            "publishedAt": "2026-12-01T00:00:00+00:00",
            "minSupportedVersion": "1.0.0.17",
            "cohort": cohort,
        }

    @classmethod
    def channel(cls, versions=None, latest="1.0.0.22"):
        versions = versions or {version: cls.release(version) for version in (
            "1.0.0.17", "1.0.0.18", "1.0.0.19", "1.0.0.20", "1.0.0.21", "1.0.0.22"
        )}
        data = {
            "pluginId": "yibianhui.classexland",
            "channel": "stable",
            "latestVersion": latest,
            "versions": versions,
        }
        (cls.data / "update-channel.php").write_text(json.dumps(data), encoding="utf-8")

    @classmethod
    def request(cls, current="1.0.0.21", device="志成十九", method="GET", auth=True,
                query_token=False):
        query = {
            "device": device,
            "current": current,
            "channel": "stable",
            "pluginId": "yibianhui.classexland",
        }
        if query_token:
            query["token"] = TOKEN
        url = cls.base + "/update.php?" + urllib.parse.urlencode(query)
        headers = {"Authorization": "Bearer " + TOKEN} if auth else {}
        request = urllib.request.Request(url, headers=headers, method=method)
        try:
            response = urllib.request.urlopen(request, timeout=5)
        except urllib.error.HTTPError as ex:
            response = ex
        with response:
            return response.status, response.headers, response.read()

    def assert_signed(self, body, headers, status=200):
        expected = hmac.new(SECRET.encode("utf-8"), body, hashlib.sha256).hexdigest()
        self.assertEqual(headers.get("X-ClassExland-Signature"), expected)

    def setUp(self):
        self.write_config(SECRET)
        self.channel()

    def test_update_returns_download_path_and_three_nearest_rollbacks(self):
        status, headers, body = self.request(current="1.0.0.17")
        self.assert_signed(body, headers, status)
        data = json.loads(body)
        self.assertTrue(data["updateAvailable"])
        self.assertEqual(data["downloadPath"], "/remote/downloads/classexland/1.0.0.22/ClassExland.cipx")
        self.assertEqual(
            [entry["version"] for entry in data["rollback"]],
            ["1.0.0.21", "1.0.0.20", "1.0.0.19"],
        )
        self.assertTrue(all(entry["downloadPath"].startswith("/remote/downloads/") for entry in data["rollback"]))

    def test_no_update_response_is_signed(self):
        status, headers, body = self.request(current="1.0.0.22")
        self.assert_signed(body, headers, status)
        data = json.loads(body)
        self.assertFalse(data["updateAvailable"])
        self.assertEqual(data["downloadPath"], "")
        self.assertEqual(data["message"], "当前已是最新版本")

    def test_cohort_excludes_then_includes_device(self):
        versions = {"1.0.0.22": self.release("1.0.0.22", ["志成十九"])}
        self.channel(versions)
        status, headers, body = self.request(device="二十天骄")
        self.assert_signed(body, headers, status)
        excluded = json.loads(body)
        self.assertFalse(excluded["updateAvailable"])
        self.assertEqual(excluded["cohort"], "not-enrolled")

        status, headers, body = self.request(device="志成十九")
        self.assert_signed(body, headers, status)
        self.assertEqual(json.loads(body)["cohort"], "enrolled")

    def test_no_offer_keeps_current_version_for_existing_client(self):
        for current, latest, cohort in [
            ("1.0.0.21", "1.0.0.22", ["QA-other"]),
            ("1.0.0.23", "1.0.0.22", "all"),
            ("1.1.0", "1.1.0.0", "all"),
            ("1.1.0.0", "1.1.0", "all"),
        ]:
            with self.subTest(current=current, latest=latest, cohort=cohort):
                self.channel({latest: self.release(latest, cohort)}, latest)
                status, headers, body = self.request(current=current, device="QA-test")
                self.assertEqual(status, 200)
                self.assert_signed(body, headers)
                result = json.loads(body)
                self.assertFalse(result["updateAvailable"])
                self.assertEqual(result["latestVersion"], current)
                self.assertEqual(result["channelLatestVersion"], latest)
                self.assertEqual(result["cohort"], "enrolled" if cohort == "all" else "not-enrolled")
                self.assertEqual(result["rollback"], [])
                for field in ("downloadPath", "downloadUrl", "sha256", "size"):
                    self.assertFalse(result[field])

    def test_rollback_includes_previous_current_but_not_invalid_or_other_cohorts(self):
        target = "1.0.0.22"
        versions = {v: self.release(v) for v in (
            "1.0.0.17", "1.0.0.18", "1.0.0.19", "1.0.0.20", "1.0.0.21", target, "1.0.0.23"
        )}
        versions["1.0.0.20"]["cohort"] = ["QA-other"]
        versions["1.0.0.19"]["sha256"] = "invalid"
        self.channel(versions, target)
        status, headers, body = self.request(current="1.0.0.21", device="QA-test")
        self.assertEqual(status, 200)
        self.assert_signed(body, headers)
        result = json.loads(body)
        self.assertTrue(result["updateAvailable"])
        self.assertEqual(result["latestVersion"], target)
        self.assertEqual(result["channelLatestVersion"], target)
        self.assertEqual([v["version"] for v in result["rollback"]], ["1.0.0.21", "1.0.0.18", "1.0.0.17"])

    def test_bad_metadata_is_rejected_and_signed(self):
        versions = {"1.0.0.22": self.release("1.0.0.22")}
        versions["1.0.0.22"]["sha256"] = "bad"
        self.channel(versions)
        status, headers, body = self.request()
        self.assert_signed(body, headers, status)
        self.assertEqual(status, 503)
        self.assertEqual(json.loads(body)["error"], "invalid_release_metadata")

    def test_bearer_get_and_version_validation(self):
        status, headers, body = self.request(auth=False)
        self.assert_signed(body, headers, status)
        self.assertEqual(status, 401)

        status, headers, body = self.request(auth=False, query_token=True)
        self.assert_signed(body, headers, status)
        self.assertEqual(status, 401)

        status, headers, body = self.request(method="POST")
        self.assert_signed(body, headers, status)
        self.assertEqual(status, 405)
        self.assertEqual(headers.get("Allow"), "GET")

        status, headers, body = self.request(current="1.0.0.22-beta")
        self.assert_signed(body, headers, status)
        self.assertEqual(status, 400)
        self.assertEqual(json.loads(body)["error"], "invalid_current_version")

    def test_missing_hmac_fails_closed(self):
        self.write_config("")
        status, headers, body = self.request()
        self.assertEqual(status, 503)
        self.assertIsNone(headers.get("X-ClassExland-Signature"))
        self.assertEqual(json.loads(body)["error"], "hmac_required")


if __name__ == "__main__":
    unittest.main()
