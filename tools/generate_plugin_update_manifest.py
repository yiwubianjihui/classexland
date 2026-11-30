#!/usr/bin/env python3
"""生成或合并 ClassExland 稳定通道的插件更新清单。"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import sys
import tempfile
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Tuple
from urllib.parse import urlsplit

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

PLUGIN_ID = "yibianhui.classexland"
CHANNEL = "stable"
API_VERSION = "2.0.0.0"
VERSION_RE = re.compile(r"^\d+\.\d+\.\d+(?:\.\d+)?$")
SHA256_RE = re.compile(r"^[a-f0-9]{64}$")
PUBLISHED_AT_RE = re.compile(
    r"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})$"
)
DEVICE_RE = re.compile(r"^[^\W_][\w\u3400-\u9fff \-_.()（）]*$", re.UNICODE)
DOWNLOAD_PATH_RE = re.compile(
    r"^/remote/downloads/classexland/(\d+\.\d+\.\d+(?:\.\d+)?)/ClassExland\.cipx$"
)


def version_key(value: str) -> Tuple[int, int, int, int]:
    """与 update.php 一致：三/四段版本按数值比较，缺省段补 0。"""
    if not VERSION_RE.fullmatch(value):
        raise ValueError("版本号格式无效")
    parts = [int(part) for part in value.split(".")]
    return tuple((parts + [0, 0, 0, 0])[:4])  # type: ignore[return-value]


def validate_version(value: str, field: str = "version") -> str:
    if not isinstance(value, str) or not VERSION_RE.fullmatch(value):
        raise ValueError("%s 格式无效" % field)
    return value


def _yaml_scalar(value: str) -> str:
    value = value.strip()
    if not value:
        return ""
    if value.startswith('"'):
        try:
            parsed = json.loads(value)
        except json.JSONDecodeError as ex:
            raise ValueError("manifest.yml 双引号值无效") from ex
        if not isinstance(parsed, str):
            raise ValueError("manifest.yml 标量必须是字符串")
        return parsed
    if value.startswith("'"):
        if len(value) < 2 or not value.endswith("'"):
            raise ValueError("manifest.yml 单引号值无效")
        return value[1:-1].replace("''", "'")
    return re.split(r"\s+#", value, maxsplit=1)[0].rstrip()


def read_cipx_manifest(path: Path) -> Dict[str, str]:
    if not path.is_file():
        raise ValueError("cipx 不存在")
    try:
        with zipfile.ZipFile(path) as archive:
            names = [
                name
                for name in archive.namelist()
                if name.replace("\\", "/") == "manifest.yml"
            ]
            if len(names) != 1:
                raise ValueError("cipx 中必须恰好包含一个 manifest.yml")
            text = archive.read(names[0]).decode("utf-8-sig")
    except (zipfile.BadZipFile, UnicodeDecodeError) as ex:
        raise ValueError("cipx 不是有效的 ZIP/manifest 包") from ex

    fields: Dict[str, str] = {}
    for line in text.splitlines():
        if not line or line[0].isspace() or line.lstrip().startswith("#"):
            continue
        match = re.match(r"^([A-Za-z][A-Za-z0-9]*):\s*(.*)$", line)
        if not match:
            continue
        key, raw = match.groups()
        if key in fields:
            raise ValueError("manifest.yml 存在重复字段: %s" % key)
        fields[key] = _yaml_scalar(raw)
    for key in ("id", "version", "apiVersion"):
        if not fields.get(key):
            raise ValueError("cipx manifest 缺少 %s" % key)
    return fields


def validate_cipx(path: Path, version: str) -> Dict[str, str]:
    validate_version(version)
    fields = read_cipx_manifest(path)
    if fields["id"] != PLUGIN_ID:
        raise ValueError("cipx manifest id 不匹配")
    if fields["version"] != version:
        raise ValueError("cipx manifest version 不匹配")
    if fields["apiVersion"] != API_VERSION:
        raise ValueError("cipx manifest apiVersion 不匹配")
    return fields


def _https_url(value: str, field: str, allow_empty: bool = False) -> str:
    if allow_empty and value == "":
        return ""
    try:
        parts = urlsplit(value)
    except ValueError as ex:
        raise ValueError("%s 不是有效 URL" % field) from ex
    if (
        parts.scheme != "https"
        or not parts.hostname
        or parts.username is not None
        or parts.password is not None
        or parts.query
        or parts.fragment
    ):
        raise ValueError("%s 必须是不含凭据/查询/片段的 HTTPS URL" % field)
    return value


def normalize_download_base(value: str) -> str:
    _https_url(value, "download-base")
    parts = urlsplit(value)
    path = parts.path.rstrip("/")
    if not path.endswith("/remote/downloads/classexland"):
        raise ValueError("download-base 必须以 /remote/downloads/classexland 结尾")
    return "%s://%s%s" % (parts.scheme, parts.netloc, path)


def parse_cohort(value: str) -> Any:
    value = value.strip()
    if value == "all":
        return "all"
    devices = [item.strip() for item in value.split(",")]
    if not devices or any(not item for item in devices):
        raise ValueError("cohort 必须是 all 或非空设备名列表")
    if len(set(devices)) != len(devices):
        raise ValueError("cohort 设备名不能重复")
    for device in devices:
        if len(device) > 40 or not DEVICE_RE.fullmatch(device):
            raise ValueError("cohort 包含无效设备名")
    return devices


def validate_release_entry(entry: Any, version: str) -> Dict[str, Any]:
    validate_version(version, "versions 键")
    if not isinstance(entry, dict):
        raise ValueError("版本元数据必须是对象")
    if entry.get("version", version) != version:
        raise ValueError("版本元数据 version 与键不一致")

    path = entry.get("downloadPath")
    match = DOWNLOAD_PATH_RE.fullmatch(path) if isinstance(path, str) else None
    if not match or match.group(1) != version:
        raise ValueError("downloadPath 与版本不一致或不安全")
    url = _https_url(entry.get("downloadUrl", ""), "downloadUrl")
    if urlsplit(url).path != path:
        raise ValueError("downloadUrl 路径必须与 downloadPath 一致")

    digest = entry.get("sha256")
    size = entry.get("size")
    if not isinstance(digest, str) or not SHA256_RE.fullmatch(digest):
        raise ValueError("sha256 格式无效")
    if isinstance(size, bool) or not isinstance(size, int) or size <= 0:
        raise ValueError("size 必须是正整数")

    release_url = _https_url(entry.get("releaseUrl", ""), "releaseUrl", allow_empty=True)
    published_at = entry.get("publishedAt")
    if not isinstance(published_at, str) or not PUBLISHED_AT_RE.fullmatch(published_at):
        raise ValueError("publishedAt 必须是带时区的 ISO8601")
    try:
        datetime.fromisoformat(published_at.replace("Z", "+00:00"))
    except ValueError as ex:
        raise ValueError("publishedAt 必须是 ISO8601") from ex

    minimum = validate_version(entry.get("minSupportedVersion", ""), "minSupportedVersion")
    if version_key(minimum) > version_key(version):
        raise ValueError("minSupportedVersion 不能高于版本本身")

    cohort = entry.get("cohort", "all")
    if cohort != "all":
        if not isinstance(cohort, list) or not cohort:
            raise ValueError("cohort 必须是 all 或非空设备名数组")
        if len(set(cohort)) != len(cohort):
            raise ValueError("cohort 设备名不能重复")
        for device in cohort:
            if not isinstance(device, str) or len(device) > 40 or not DEVICE_RE.fullmatch(device):
                raise ValueError("cohort 包含无效设备名")

    normalized = dict(entry)
    normalized.update(
        {
            "version": version,
            "downloadPath": path,
            "downloadUrl": url,
            "sha256": digest,
            "size": size,
            "releaseUrl": release_url,
            "publishedAt": published_at,
            "minSupportedVersion": minimum,
            "cohort": cohort,
        }
    )
    return normalized


def decode_manifest_text(text: str) -> Dict[str, Any]:
    """读取纯 JSON 或本工具/服务端使用的 PHP guard + JSON。"""
    stripped = text.lstrip("\ufeff")
    if stripped.startswith("<?php"):
        lines = stripped.splitlines()
        if not lines or lines[0].strip() not in ("<?php exit; ?>", "<?php exit;"):
            raise ValueError("更新清单 PHP guard 无效")
        stripped = "\n".join(lines[1:])
    try:
        data = json.loads(stripped)
    except json.JSONDecodeError as ex:
        raise ValueError("更新清单不是合法 JSON") from ex
    if not isinstance(data, dict):
        raise ValueError("更新清单必须是 JSON 对象")
    return data


def read_manifest(path: Path) -> Dict[str, Any]:
    if not path.is_file():
        return {"pluginId": PLUGIN_ID, "channel": CHANNEL, "latestVersion": "", "versions": {}}
    return decode_manifest_text(path.read_text(encoding="utf-8-sig"))


def normalize_manifest(manifest: Dict[str, Any]) -> Dict[str, Any]:
    if not manifest:
        manifest = {"pluginId": PLUGIN_ID, "channel": CHANNEL, "latestVersion": "", "versions": {}}
    if manifest.get("pluginId") != PLUGIN_ID or manifest.get("channel") != CHANNEL:
        raise ValueError("现有清单 pluginId/channel 不匹配")
    versions = manifest.get("versions")
    if not isinstance(versions, dict):
        raise ValueError("现有清单 versions 必须是对象")
    normalized_versions: Dict[str, Dict[str, Any]] = {}
    for version, entry in versions.items():
        normalized_versions[version] = validate_release_entry(entry, version)
    latest = manifest.get("latestVersion", "")
    if latest:
        validate_version(latest, "latestVersion")
        if latest not in normalized_versions:
            raise ValueError("latestVersion 在 versions 中不存在")
    return {
        "pluginId": PLUGIN_ID,
        "channel": CHANNEL,
        "latestVersion": latest,
        "versions": normalized_versions,
    }


def build_manifest(cipx: Path, version: str, download_base: str, release_url: str = "",
                   min_supported_version: str = "1.0.0.21", cohort: Any = "all",
                   published_at: str = "", existing: Dict[str, Any] = None) -> Dict[str, Any]:
    validate_cipx(cipx, version)
    validate_version(min_supported_version, "minSupportedVersion")
    if version_key(min_supported_version) > version_key(version):
        raise ValueError("minSupportedVersion 不能高于版本本身")
    if isinstance(cohort, str):
        cohort = parse_cohort(cohort)
    elif cohort != "all":
        if not isinstance(cohort, list) or not cohort:
            raise ValueError("cohort 必须是 all 或非空设备名数组")
        cohort = parse_cohort(",".join(cohort))
    release_url = _https_url(release_url, "releaseUrl", allow_empty=True)
    published_at = published_at or datetime.now(timezone.utc).isoformat(timespec="seconds")
    if not PUBLISHED_AT_RE.fullmatch(published_at):
        raise ValueError("publishedAt 必须是带时区的 ISO8601")
    try:
        datetime.fromisoformat(published_at.replace("Z", "+00:00"))
    except ValueError as ex:
        raise ValueError("publishedAt 必须是 ISO8601") from ex

    data = cipx.read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    base = normalize_download_base(download_base)
    download_path = "/remote/downloads/classexland/%s/ClassExland.cipx" % version
    entry = {
        "version": version,
        "downloadPath": download_path,
        "downloadUrl": base + "/" + version + "/ClassExland.cipx",
        "sha256": digest,
        "size": len(data),
        "releaseUrl": release_url,
        "publishedAt": published_at,
        "minSupportedVersion": min_supported_version,
        "cohort": cohort,
    }

    manifest = normalize_manifest(existing or {})
    old = manifest["versions"].get(version)
    if old and (old["sha256"] != digest or old["size"] != len(data)):
        raise ValueError("同版本 cipx 不可变：SHA256/size 与历史记录不一致")
    manifest["versions"][version] = entry
    if not manifest["latestVersion"] or version_key(version) > version_key(manifest["latestVersion"]):
        manifest["latestVersion"] = version
    return normalize_manifest(manifest)


def atomic_write_json(path: Path, manifest: Dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    payload = json.dumps(manifest, ensure_ascii=False, indent=2) + "\n"
    fd, temp_name = tempfile.mkstemp(prefix=path.name + ".", suffix=".tmp", dir=str(path.parent))
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(payload)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temp_name, path)
    finally:
        if os.path.exists(temp_name):
            os.unlink(temp_name)


def php_guard_json(manifest: Dict[str, Any]) -> str:
    payload = json.dumps(manifest, ensure_ascii=False, separators=(",", ":"))
    return "<?php exit; ?>\n" + payload + "\n"


def main(argv: List[str] = None) -> int:
    parser = argparse.ArgumentParser(description="生成或合并 ClassExland 稳定通道插件更新清单")
    parser.add_argument("--cipx", type=Path, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--download-base", required=True,
                        help="例如 https://classisland.yibianhui.cn/remote/downloads/classexland")
    parser.add_argument("--release-url", default="")
    parser.add_argument("--min-supported", default="1.0.0.21")
    parser.add_argument("--cohort", default="all", help="all 或逗号分隔的设备名")
    parser.add_argument("--published-at", default="", help="可选 ISO8601，默认当前 UTC 时间")
    parser.add_argument("--output", type=Path, required=True,
                        help="纯 JSON；若已存在则校验并合并历史版本")
    args = parser.parse_args(argv)

    try:
        existing = read_manifest(args.output)
        manifest = build_manifest(
            cipx=args.cipx,
            version=args.version,
            download_base=args.download_base,
            release_url=args.release_url,
            min_supported_version=args.min_supported,
            cohort=args.cohort,
            published_at=args.published_at,
            existing=existing,
        )
        atomic_write_json(args.output, manifest)
    except (OSError, ValueError) as ex:
        print("生成更新清单失败: %s" % ex, file=sys.stderr)
        return 2

    entry = manifest["versions"][args.version]
    print(json.dumps({
        "output": str(args.output),
        "latestVersion": manifest["latestVersion"],
        "version": args.version,
        "downloadPath": entry["downloadPath"],
        "downloadUrl": entry["downloadUrl"],
        "sha256": entry["sha256"],
        "size": entry["size"],
        "cohort": entry["cohort"],
    }, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
