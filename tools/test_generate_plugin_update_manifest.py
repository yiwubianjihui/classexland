# -*- coding: utf-8 -*-
from __future__ import annotations

import hashlib
import json
import tempfile
import unittest
import zipfile
from pathlib import Path
import sys

TOOLS_DIR = Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import generate_plugin_update_manifest as gen


class ManifestGeneratorTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)

    def tearDown(self):
        self.temp.cleanup()

    def cipx(self, version="1.0.0.22", plugin_id=gen.PLUGIN_ID, api_version=gen.API_VERSION,
             manifest_version=None, payload=b"cipx-test-payload"):
        path = self.root / ("ClassExland-%s.cipx" % version)
        manifest = (
            "id: %s\n"
            "version: %s\n"
            "apiVersion: %s\n"
            "entranceAssembly: ClassExland.dll\n"
        ) % (plugin_id, manifest_version or version, api_version)
        with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as archive:
            archive.writestr("manifest.yml", manifest)
            archive.writestr("ClassExland.dll", payload)
        return path

    def build(self, cipx, version="1.0.0.22", **kwargs):
        options = {
            "cipx": cipx,
            "version": version,
            "download_base": "https://example.com/remote/downloads/classexland",
            "release_url": "https://example.com/releases/1.0.0.22",
            "min_supported_version": "1.0.0.21",
            "cohort": "all",
            "published_at": "2026-12-01T00:00:00+00:00",
        }
        options.update(kwargs)
        return gen.build_manifest(**options)

    def test_version_compare_is_numeric_and_pads_missing_part(self):
        self.assertGreater(gen.version_key("1.0.0.10"), gen.version_key("1.0.0.9"))
        self.assertEqual(gen.version_key("1.0.0"), gen.version_key("1.0.0.0"))
        with self.assertRaises(ValueError):
            gen.version_key("1.0.0-beta")

    def test_outputs_all_protocol_fields(self):
        cipx = self.cipx()
        manifest = self.build(cipx, cohort="志成十九,二十天骄")
        entry = manifest["versions"]["1.0.0.22"]
        self.assertEqual(manifest["latestVersion"], "1.0.0.22")
        self.assertEqual(entry["downloadPath"], "/remote/downloads/classexland/1.0.0.22/ClassExland.cipx")
        self.assertEqual(
            entry["downloadUrl"],
            "https://example.com/remote/downloads/classexland/1.0.0.22/ClassExland.cipx",
        )
        self.assertEqual(entry["sha256"], hashlib.sha256(cipx.read_bytes()).hexdigest())
        self.assertEqual(entry["size"], cipx.stat().st_size)
        self.assertEqual(entry["releaseUrl"], "https://example.com/releases/1.0.0.22")
        self.assertEqual(entry["publishedAt"], "2026-12-01T00:00:00+00:00")
        self.assertEqual(entry["minSupportedVersion"], "1.0.0.21")
        self.assertEqual(entry["cohort"], ["志成十九", "二十天骄"])

    def test_merges_history_without_regressing_latest(self):
        latest = self.build(self.cipx("1.0.0.22"), "1.0.0.22")
        older = self.build(self.cipx("1.0.0.21"), "1.0.0.21", existing=latest)
        self.assertEqual(older["latestVersion"], "1.0.0.22")
        self.assertEqual(set(older["versions"]), {"1.0.0.21", "1.0.0.22"})

    def test_same_version_is_immutable_but_cohort_can_change(self):
        cipx = self.cipx()
        first = self.build(cipx)
        changed_cohort = self.build(cipx, cohort="志成十九", existing=first)
        self.assertEqual(changed_cohort["versions"]["1.0.0.22"]["cohort"], ["志成十九"])
        changed_payload = self.cipx(payload=b"different")
        with self.assertRaisesRegex(ValueError, "不可变"):
            self.build(changed_payload, existing=first)

    def test_rejects_bad_cipx_manifest_metadata(self):
        cases = (
            {"plugin_id": "wrong.plugin"},
            {"manifest_version": "1.0.0.21"},
            {"api_version": "1.0.0.0"},
        )
        for kwargs in cases:
            with self.subTest(kwargs=kwargs), self.assertRaises(ValueError):
                gen.validate_cipx(self.cipx(**kwargs), "1.0.0.22")

    def test_rejects_bad_existing_release_metadata(self):
        manifest = self.build(self.cipx())
        manifest["versions"]["1.0.0.22"]["sha256"] = "not-a-hash"
        with self.assertRaisesRegex(ValueError, "sha256"):
            gen.normalize_manifest(manifest)

    def test_rejects_unsafe_download_base_and_cohort(self):
        cipx = self.cipx()
        with self.assertRaises(ValueError):
            self.build(cipx, download_base="http://example.com/remote/downloads/classexland")
        with self.assertRaises(ValueError):
            self.build(cipx, cohort="")
        with self.assertRaises(ValueError):
            self.build(cipx, cohort="_bad")

    def test_php_guard_json_round_trip(self):
        manifest = self.build(self.cipx())
        decoded = gen.decode_manifest_text(gen.php_guard_json(manifest))
        self.assertEqual(decoded, manifest)

    def test_cli_writes_json_and_can_merge_it(self):
        output = self.root / "update-channel.json"
        cipx22 = self.cipx("1.0.0.22")
        cipx21 = self.cipx("1.0.0.21")
        common = [
            "--download-base", "https://example.com/remote/downloads/classexland",
            "--published-at", "2026-12-01T00:00:00+00:00",
            "--output", str(output),
        ]
        self.assertEqual(gen.main(["--cipx", str(cipx22), "--version", "1.0.0.22"] + common), 0)
        self.assertEqual(gen.main(["--cipx", str(cipx21), "--version", "1.0.0.21"] + common), 0)
        data = json.loads(output.read_text(encoding="utf-8"))
        self.assertEqual(data["latestVersion"], "1.0.0.22")
        self.assertEqual(len(data["versions"]), 2)


if __name__ == "__main__":
    unittest.main()
