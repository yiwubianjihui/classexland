from __future__ import annotations

import hashlib
import importlib.util
import json
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
SCRIPT = REPO / "tools/verify_release_assets.py"
SPEC = importlib.util.spec_from_file_location("verify_release_assets", SCRIPT)
assert SPEC and SPEC.loader
verifier = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(verifier)

# 版本号从仓库读，避免每次升版都要来改测试
VERSION = verifier.read_project_version(REPO / "src/ClassExland/ClassExland.csproj")
MANIFEST = f"""id: yibianhui.classexland
name: ClassExland
description: test
entranceAssembly: ClassExland.dll
apiVersion: 2.0.0.0
version: {VERSION}
author: yibianhui
"""


class ReleaseAssetTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.repo = self.root / "repo"
        self.assets = self.root / "assets"
        self.assets.mkdir()
        source = self.repo / "src/ClassExland"
        source.mkdir(parents=True)
        (source / "ClassExland.csproj").write_text(
            f"<Project><PropertyGroup><Version>{VERSION}</Version></PropertyGroup></Project>",
            encoding="utf-8",
        )
        (source / "manifest.yml").write_text(MANIFEST, encoding="utf-8")
        (self.repo / "plugin-index.yml").write_text(
            (REPO / "plugin-index.yml").read_text(encoding="utf-8"), encoding="utf-8"
        )
        self.cipx = self.assets / "ClassExland.cipx"
        with zipfile.ZipFile(self.cipx, "w") as archive:
            archive.writestr("manifest.yml", MANIFEST)
            archive.writestr("ClassExland.dll", "test assembly")
        self.sha256 = hashlib.sha256(self.cipx.read_bytes()).hexdigest()
        self.size = self.cipx.stat().st_size
        (self.assets / "SHA256SUMS").write_text(
            f"{self.sha256}  ClassExland.cipx\n", encoding="ascii"
        )
        (self.assets / "MD5SUMS").write_text(
            f"{hashlib.md5(self.cipx.read_bytes()).hexdigest()}  ClassExland.cipx\n", encoding="ascii"
        )
        (self.assets / "RELEASE_NOTES.md").write_text(
            "## ClassExland "
            + VERSION
            + '\n\n<!-- CLASSISLAND_PKG_MD5 {"ClassExland.cipx": "'
            + hashlib.md5(self.cipx.read_bytes()).hexdigest()
            + '"} -->\n',
            encoding="utf-8",
        )
        path = f"/remote/downloads/classexland/{VERSION}/ClassExland.cipx"
        url = "https://classisland.yibianhui.cn" + path
        release = f"https://github.com/yiwubianjihui/classexland/releases/tag/{VERSION}"
        entry = {
            "version": VERSION,
            "sha256": self.sha256,
            "size": self.size,
            "downloadUrl": url,
            "releaseUrl": release,
        }
        update = {
            "pluginId": "yibianhui.classexland",
            "channel": "stable",
            "latestVersion": VERSION,
            "downloadPath": path,
            **entry,
            "versions": {VERSION: entry},
        }
        self.update_path = self.assets / "update.json"
        self.update_path.write_text(json.dumps(update), encoding="utf-8")

    def verify(self, tag: str | None = VERSION) -> None:
        verifier.validate_assets(self.repo, self.assets, VERSION, tag)

    def test_accepts_complete_release_and_both_tag_styles(self) -> None:
        self.verify()
        self.verify("v" + VERSION)

    def test_rejects_mismatched_tag(self) -> None:
        for tag in ("v1.0.0.21", "1.0.0.21", "version-1.0.0.22", "v1.0.0.22-beta"):
            with self.subTest(tag=tag), self.assertRaises(verifier.VerificationError):
                self.verify(tag)

    def test_rejects_bad_sha256(self) -> None:
        (self.assets / "SHA256SUMS").write_text("0" * 64 + "  ClassExland.cipx\n")
        with self.assertRaisesRegex(verifier.VerificationError, "SHA256SUMS"):
            self.verify()

    def test_rejects_bad_md5(self) -> None:
        (self.assets / "MD5SUMS").write_text("0" * 32 + "  ClassExland.cipx\n")
        with self.assertRaisesRegex(verifier.VerificationError, "MD5SUMS"):
            self.verify()

    def test_rejects_update_hash_size_and_path_mismatch(self) -> None:
        original = json.loads(self.update_path.read_text(encoding="utf-8"))
        for key, value in (
            ("sha256", "0" * 64),
            ("size", self.size + 1),
            ("downloadPath", "/other/ClassExland.cipx"),
            ("releaseUrl", "http://github.com/yiwubianjihui/classexland/releases/tag/" + VERSION),
        ):
            update = {**original, key: value}
            self.update_path.write_text(json.dumps(update), encoding="utf-8")
            with self.subTest(key=key), self.assertRaisesRegex(verifier.VerificationError, key):
                self.verify()

    def test_rejects_duplicate_packaged_manifest(self) -> None:
        with zipfile.ZipFile(self.cipx, "a") as archive:
            archive.writestr("nested/manifest.yml", MANIFEST)
        with self.assertRaisesRegex(verifier.VerificationError, "exactly one"):
            self.verify()

    def test_rejects_missing_entrance_assembly(self) -> None:
        with zipfile.ZipFile(self.cipx, "w") as archive:
            archive.writestr("manifest.yml", MANIFEST)
        with self.assertRaisesRegex(verifier.VerificationError, "entrance assembly"):
            self.verify()

    def test_rejects_source_version_mismatch(self) -> None:
        manifest = self.repo / "src/ClassExland/manifest.yml"
        manifest.write_text(MANIFEST.replace(VERSION, "1.0.0.21"), encoding="utf-8")
        with self.assertRaisesRegex(verifier.VerificationError, "source version mismatch"):
            verifier.validate_source(self.repo, VERSION)

    def test_rejects_missing_or_wrong_release_md5_block(self) -> None:
        notes = self.assets / "RELEASE_NOTES.md"
        original = notes.read_text(encoding="utf-8")
        notes.write_text("## ClassExland " + VERSION + "\n", encoding="utf-8")
        with self.assertRaisesRegex(verifier.VerificationError, "CLASSISLAND_PKG_MD5"):
            self.verify()
        notes.write_text(
            '<!-- CLASSISLAND_PKG_MD5 {"ClassExland.cipx": "' + "0" * 32 + '"} -->', encoding="utf-8"
        )
        with self.assertRaisesRegex(verifier.VerificationError, "CLASSISLAND_PKG_MD5"):
            self.verify()
        notes.write_text(original, encoding="utf-8")
        self.verify()

    def test_rejects_plugin_index_drift(self) -> None:
        index = self.repo / "plugin-index.yml"
        index.write_text(
            index.read_text(encoding="utf-8").replace(f"version: {VERSION}", "version: 1.0.0.21"),
            encoding="utf-8",
        )
        with self.assertRaisesRegex(verifier.VerificationError, "plugin-index.yml: version"):
            verifier.validate_source(self.repo, None)

    def test_cli_returns_nonzero_on_missing_asset(self) -> None:
        (self.assets / "MD5SUMS").unlink()
        result = subprocess.run(
            [sys.executable, str(SCRIPT), "--assets-dir", str(self.assets), "--repo", str(self.repo)],
            capture_output=True,
            text=True,
        )
        self.assertEqual(result.returncode, 1)
        self.assertIn("missing MD5SUMS", result.stderr)


if __name__ == "__main__":
    unittest.main()
