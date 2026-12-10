#!/usr/bin/env python3
"""Verify ClassExland release assets before publishing them.

Uses only the Python standard library so it can run on a clean Windows runner.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
import zipfile
from pathlib import Path
from urllib.parse import urlsplit

PLUGIN_ID = "yibianhui.classexland"
REPOSITORY = "yiwubianjihui/classexland"
ASSET_NAME = "ClassExland.cipx"
RELEASE_NOTES_NAME = "RELEASE_NOTES.md"
VERSION_RE = re.compile(r"\d+\.\d+\.\d+\.\d+")
DOWNLOAD_PATH = "/remote/downloads/classexland/{version}/ClassExland.cipx"
RELEASE_URL = "https://github.com/{repo}/releases/tag/{tag}"
# ClassIsland 插件市场要求 Release 正文带这一段注释 JSON，否则插件不会出现在市场里。
MD5_BLOCK_RE = re.compile(r"CLASSISLAND_PKG_MD5\s*(\{.*?\})", re.DOTALL)


class VerificationError(ValueError):
    """A release asset failed validation."""


def read_project_version(csproj: Path) -> str:
    match = re.search(
        r"<Version>\s*([^<]+?)\s*</Version>",
        csproj.read_text(encoding="utf-8-sig"),
    )
    if not match:
        raise VerificationError(f"{csproj}: missing <Version>")
    version = match.group(1).strip()
    if not VERSION_RE.fullmatch(version):
        raise VerificationError(f"{csproj}: invalid version {version!r}")
    return version


def read_manifest_text(text: str, source: str) -> dict[str, str]:
    """Read the flat string fields used by the ClassIsland plugin manifest."""
    fields: dict[str, str] = {}
    for line in text.splitlines():
        match = re.match(r"^([A-Za-z][A-Za-z0-9]*):\s*(.*?)\s*$", line)
        if not match:
            continue
        key, value = match.groups()
        if len(value) >= 2 and value[0] == value[-1] and value[0] in "\"'":
            value = value[1:-1]
        fields[key] = value
    for required in ("id", "name", "entranceAssembly", "apiVersion", "version", "author"):
        if not fields.get(required):
            raise VerificationError(f"{source}: missing {required}")
    return fields


def read_source_manifest(path: Path) -> dict[str, str]:
    return read_manifest_text(path.read_text(encoding="utf-8-sig"), str(path))


def validate_plugin_index(path: Path, manifest: dict[str, str]) -> None:
    index = read_manifest_text(path.read_text(encoding="utf-8-sig"), str(path))
    expected = {
        "id": manifest["id"],
        "name": manifest["name"],
        "entranceAssembly": manifest["entranceAssembly"],
        "apiVersion": manifest["apiVersion"],
        "version": manifest["version"],
        "author": manifest["author"],
        "repoOwner": "yiwubianjihui",
        "repoName": "classexland",
        "assetsRoot": "main/src/ClassExland",
        "artifactName": ASSET_NAME,
    }
    for key, value in expected.items():
        if index.get(key) != value:
            raise VerificationError(f"plugin-index.yml: {key} must be {value!r}")
    platforms = re.search(
        r"(?ms)^supportedOSPlatforms:\s*\n((?:[ \t]+-[ \t]+[^\n]+\n?)+)",
        path.read_text(encoding="utf-8-sig"),
    )
    if not platforms or not re.search(r"(?m)^\s*-\s*Windows\s*$", platforms.group(1)):
        raise VerificationError("plugin-index.yml: supportedOSPlatforms must include Windows")


def validate_tag(tag: str, version: str) -> str:
    """Require both vX.Y.Z.W and X.Y.Z.W tags to match the project version."""
    value = tag[1:] if tag.startswith("v") else tag
    if not VERSION_RE.fullmatch(value):
        raise VerificationError(f"tag must be vX.Y.Z.W or X.Y.Z.W, got {tag!r}")
    if value != version:
        raise VerificationError(f"tag {tag!r} does not match project version {version!r}")
    return value


def validate_source(repo: Path, tag: str | None) -> str:
    project_version = read_project_version(repo / "src/ClassExland/ClassExland.csproj")
    manifest = read_source_manifest(repo / "src/ClassExland/manifest.yml")
    if manifest["id"] != PLUGIN_ID:
        raise VerificationError(f"manifest id must be {PLUGIN_ID!r}")
    if manifest["apiVersion"] != "2.0.0.0":
        raise VerificationError("manifest apiVersion must be 2.0.0.0")
    if manifest["version"] != project_version:
        raise VerificationError(
            f"source version mismatch: csproj={project_version}, manifest={manifest['version']}"
        )
    validate_plugin_index(repo / "plugin-index.yml", manifest)
    if tag:
        validate_tag(tag, project_version)
    return project_version


def validate_cipx(path: Path, manifest: dict[str, str]) -> None:
    if not path.is_file():
        raise VerificationError(f"missing {path.name}")
    if path.stat().st_size == 0:
        raise VerificationError(f"{path.name} is empty")
    try:
        with zipfile.ZipFile(path) as archive:
            bad_member = archive.testzip()
            if bad_member:
                raise VerificationError(f"corrupt ZIP member: {bad_member}")
            names = [
                name for name in archive.namelist()
                if name.replace("\\", "/").rsplit("/", 1)[-1] == "manifest.yml"
            ]
            if len(names) != 1:
                raise VerificationError("cipx must contain exactly one manifest.yml")
            packaged = read_manifest_text(
                archive.read(names[0]).decode("utf-8-sig"), f"{path.name}:{names[0]}"
            )
            for key in ("id", "name", "entranceAssembly", "apiVersion", "version", "author"):
                if packaged[key] != manifest[key]:
                    raise VerificationError(
                        f"cipx manifest {key} mismatch: {packaged[key]!r} != {manifest[key]!r}"
                    )
            entries = {
                name.replace("\\", "/").rsplit("/", 1)[-1] for name in archive.namelist()
            }
            if manifest["entranceAssembly"] not in entries:
                raise VerificationError("cipx is missing its entrance assembly")
    except zipfile.BadZipFile as exc:
        raise VerificationError(f"{path.name} is not a valid ZIP/cipx: {exc}") from exc


def read_checksum(path: Path, algorithm: str) -> str:
    if not path.is_file():
        raise VerificationError(f"missing {path.name}")
    lines = path.read_text(encoding="ascii").splitlines()
    if len(lines) != 1:
        raise VerificationError(f"{path.name} must contain exactly one checksum line")
    match = re.fullmatch(r"([0-9a-fA-F]+)\s+\*?(.+)\s*", lines[0])
    if not match:
        raise VerificationError(f"invalid {algorithm} checksum line")
    digest, filename = match.groups()
    expected_length = 32 if algorithm == "md5" else 64
    if len(digest) != expected_length:
        raise VerificationError(f"invalid {algorithm} digest length")
    if filename != ASSET_NAME:
        raise VerificationError(f"{path.name} must reference only {ASSET_NAME}")
    return digest.lower()


def validate_https_url(value: str, field: str) -> None:
    parsed = urlsplit(value)
    if parsed.scheme != "https" or not parsed.netloc or parsed.username or parsed.password:
        raise VerificationError(f"{field} must be an HTTPS URL without credentials")


def validate_update(path: Path, version: str, digest: str, size: int, tag: str) -> None:
    if not path.is_file():
        raise VerificationError("missing update.json")
    try:
        update = json.loads(path.read_text(encoding="utf-8-sig"))
    except (json.JSONDecodeError, UnicodeDecodeError) as exc:
        raise VerificationError(f"invalid update.json: {exc}") from exc
    if not isinstance(update, dict):
        raise VerificationError("update.json must contain a JSON object")
    if update.get("pluginId") != PLUGIN_ID or update.get("channel") != "stable":
        raise VerificationError("update.json pluginId/channel mismatch")
    if update.get("latestVersion") != version or update.get("version") != version:
        raise VerificationError("update.json latestVersion/version mismatch")
    if update.get("sha256") != digest:
        raise VerificationError("update.json sha256 mismatch")
    if type(update.get("size")) is not int or update["size"] != size:
        raise VerificationError("update.json size mismatch")
    download_path = DOWNLOAD_PATH.format(version=version)
    release_url = RELEASE_URL.format(repo=REPOSITORY, tag=tag)
    if update.get("downloadPath") != download_path:
        raise VerificationError("update.json downloadPath mismatch")
    validate_https_url(update.get("downloadUrl", ""), "update.json downloadUrl")
    if update.get("downloadUrl") != "https://classisland.yibianhui.cn" + download_path:
        raise VerificationError("update.json downloadUrl mismatch")
    validate_https_url(update.get("releaseUrl", ""), "update.json releaseUrl")
    if update.get("releaseUrl") != release_url:
        raise VerificationError("update.json releaseUrl mismatch")

    versions = update.get("versions")
    if not isinstance(versions, dict) or version not in versions:
        raise VerificationError("update.json versions entry is missing")
    entry = versions[version]
    if not isinstance(entry, dict):
        raise VerificationError("update.json version entry must be an object")
    for key in ("version", "sha256", "size", "downloadUrl", "releaseUrl"):
        if entry.get(key) != update.get(key):
            raise VerificationError(f"update.json versions[{version}].{key} mismatch")


def validate_release_notes(path: Path, md5: str) -> None:
    """插件市场只认 Release 正文里的 `CLASSISLAND_PKG_MD5` 注释块，必须与 cipx 一致。"""
    if not path.is_file():
        raise VerificationError(f"missing {RELEASE_NOTES_NAME}")
    match = MD5_BLOCK_RE.search(path.read_text(encoding="utf-8-sig"))
    if not match:
        raise VerificationError(f"{RELEASE_NOTES_NAME} must contain a CLASSISLAND_PKG_MD5 block")
    try:
        block = json.loads(match.group(1))
    except json.JSONDecodeError as exc:
        raise VerificationError(f"{RELEASE_NOTES_NAME}: invalid CLASSISLAND_PKG_MD5 JSON: {exc}") from exc
    if not isinstance(block, dict) or block.get(ASSET_NAME) != md5:
        raise VerificationError(
            f"{RELEASE_NOTES_NAME}: CLASSISLAND_PKG_MD5 must contain the real MD5 of {ASSET_NAME}"
        )


def validate_assets(repo: Path, assets: Path, version: str, tag: str | None) -> None:
    release_tag = validate_tag(tag, version) if tag else version
    source_manifest = read_source_manifest(repo / "src/ClassExland/manifest.yml")
    cipx = assets / ASSET_NAME
    validate_cipx(cipx, source_manifest)
    digest = hashlib.sha256(cipx.read_bytes()).hexdigest()
    size = cipx.stat().st_size
    md5 = hashlib.md5(cipx.read_bytes()).hexdigest()
    if read_checksum(assets / "SHA256SUMS", "sha256") != digest:
        raise VerificationError("SHA256SUMS does not match ClassExland.cipx")
    if read_checksum(assets / "MD5SUMS", "md5") != md5:
        raise VerificationError("MD5SUMS does not match ClassExland.cipx")
    validate_update(assets / "update.json", version, digest, size, release_tag)
    validate_release_notes(assets / RELEASE_NOTES_NAME, md5)


def main() -> int:
    parser = argparse.ArgumentParser(description="校验 ClassExland 发布资产")
    parser.add_argument("--assets-dir", type=Path, help="包含四个发布资产的目录")
    parser.add_argument("--repo", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--version", help="预期版本，默认读取 csproj/manifest")
    parser.add_argument("--tag", help="Git tag；vX.Y.Z.W 与 X.Y.Z.W 均须严格匹配版本")
    parser.add_argument("--source-only", action="store_true", help="只校验源码版本与 PluginIndex")
    args = parser.parse_args()
    try:
        version = validate_source(args.repo, args.tag)
        if args.version and args.version != version:
            raise VerificationError(f"expected version {args.version!r}, found {version!r}")
        if not args.source_only:
            if not args.assets_dir:
                raise VerificationError("--assets-dir is required unless --source-only is used")
            validate_assets(args.repo, args.assets_dir, version, args.tag)
    except (VerificationError, OSError, UnicodeError) as exc:
        print(f"release verification failed: {exc}", file=sys.stderr)
        return 1
    print(f"release verification passed: version={version} tag={args.tag or version}")
    return 0


if __name__ == "__main__":
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    if hasattr(sys.stderr, "reconfigure"):
        sys.stderr.reconfigure(encoding="utf-8")
    raise SystemExit(main())
