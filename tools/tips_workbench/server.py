#!/usr/bin/env python3
"""上课提示工作台（本地小服务，仅监听 127.0.0.1）。

用途：逐条查看 / 编辑 19、20 两班的「上课提示」（宿主附加设置 08f0d9c3），
改完先预览差异，再一次性写回对应班级的 YBH.json（写前自动备份）。

不用装任何依赖；只有编辑的时候才需要跑，平时不常驻。

    python tools/tips_workbench/server.py
    # 或双击 tools/tips_workbench/start.bat
"""
from __future__ import annotations

import argparse
import json
import shutil
import webbrowser
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlparse

TIPS_GUID = "08f0d9c3-c770-4093-a3d0-02f3d90c24bc"
DEFAULT_ROOT = Path(r"D:\我的文档\教学喵喵包")
ROOMS = ("19", "20")
FIELDS = ("prepText", "prepMaskText", "outdoorPrepText", "outdoorMaskText",
          "onMaskText", "offMaskText", "offOverlayText", "deltaSeconds")
# 字段名 <-> 宿主 JSON 键
FIELD_KEYS = {
    "prepText": "ClassOnPreparingText",
    "prepMaskText": "ClassOnPreparingMaskText",
    "outdoorPrepText": "OutdoorClassOnPreparingText",
    "outdoorMaskText": "OutdoorClassOnPreparingMaskText",
    "onMaskText": "ClassOnMaskText",
    "offMaskText": "ClassOffMaskText",
    "offOverlayText": "ClassOffOverlayText",
    "deltaSeconds": "ClassPreparingDeltaTime",
}
SWITCH_KEYS = {
    "onPreparing": "IsClassOnPreparingNotificationEnabled",
    "on": "IsClassOnNotificationEnabled",
    "off": "IsClassOffNotificationEnabled",
}


def profile_path(root: Path, room: str) -> Path:
    return root / f"ClassIsland-{room}" / "data" / "Profiles" / "YBH.json"


def load_json(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def read_room(root: Path, room: str) -> list[dict]:
    data = load_json(profile_path(root, room))
    rows = []
    for sid, subject in (data.get("Subjects") or {}).items():
        attached = (subject.get("AttachedObjects") or {}).get(TIPS_GUID)
        if not attached:
            continue
        row = {
            "id": sid,
            "name": subject.get("Name") or "",
            "enabled": bool(attached.get("IsAttachSettingsEnabled")),
            "teacher": subject.get("TeacherName") or "",
            "outdoor": bool(subject.get("IsOutDoor")),
        }
        for field, key in FIELD_KEYS.items():
            value = attached.get(key)
            row[field] = int(value) if field == "deltaSeconds" and isinstance(value, (int, float)) else (value or "")
        for name, key in SWITCH_KEYS.items():
            row[name] = bool(attached.get(key))
        rows.append(row)
    rows.sort(key=lambda r: r["name"])
    return rows


def diff_room(root: Path, room: str, items: list[dict]) -> list[dict]:
    current = {row["id"]: row for row in read_room(root, room)}
    changes = []
    for item in items:
        sid = item.get("id")
        old = current.get(sid)
        if not old:
            continue
        for field in ("enabled", *FIELDS, *SWITCH_KEYS):
            if field not in item:
                continue
            new_value = item[field]
            if field == "deltaSeconds":
                try:
                    new_value = int(new_value)
                except (TypeError, ValueError):
                    continue
            old_value = old.get(field)
            if old_value != new_value:
                changes.append({"id": sid, "name": old["name"], "field": field,
                                "old": old_value, "new": new_value})
    return changes


def write_room(root: Path, room: str, items: list[dict]) -> dict:
    path = profile_path(root, room)
    if not path.is_file():
        raise FileNotFoundError(str(path))
    data = load_json(path)
    changes = diff_room(root, room, items)
    if not changes:
        return {"room": room, "applied": 0, "backup": None, "changes": []}

    stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
    backup = path.with_suffix(f".json.bak-tips-{stamp}")
    shutil.copy2(path, backup)

    by_id = {item["id"]: item for item in items}
    for sid, subject in (data.get("Subjects") or {}).items():
        item = by_id.get(sid)
        if not item:
            continue
        attached = (subject.get("AttachedObjects") or {}).get(TIPS_GUID)
        if not attached:
            continue
        attached["IsAttachSettingsEnabled"] = bool(item.get("enabled", attached.get("IsAttachSettingsEnabled")))
        for field, key in FIELD_KEYS.items():
            if field in item:
                attached[key] = int(item[field]) if field == "deltaSeconds" else item[field]
        for name, key in SWITCH_KEYS.items():
            if name in item:
                attached[key] = bool(item[name])

    tmp = path.with_suffix(".json.tmp")
    tmp.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
    tmp.replace(path)
    return {"room": room, "applied": len(changes), "backup": backup.name, "changes": changes}


class Handler(BaseHTTPRequestHandler):
    root = DEFAULT_ROOT

    def log_message(self, fmt: str, *args) -> None:  # 静音，避免刷屏
        return

    def _send(self, status: int, body: bytes, ctype: str) -> None:
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def _json(self, status: int, payload: dict) -> None:
        self._send(status, json.dumps(payload, ensure_ascii=False).encode("utf-8"),
                   "application/json; charset=utf-8")

    def do_GET(self) -> None:
        path = urlparse(self.path).path
        if path in ("/", "/index.html"):
            html = (Path(__file__).with_name("index.html")).read_bytes()
            self._send(200, html, "text/html; charset=utf-8")
            return
        if path == "/api/tips":
            try:
                rooms = {}
                for room in ROOMS:
                    p = profile_path(self.root, room)
                    rooms[room] = {"profile": str(p), "exists": p.is_file(),
                                   "rows": read_room(self.root, room) if p.is_file() else []}
                self._json(200, {"ok": True, "root": str(self.root), "rooms": rooms})
            except Exception as exc:  # noqa: BLE001
                self._json(500, {"ok": False, "error": str(exc)})
            return
        self._json(404, {"ok": False, "error": "not found"})

    def do_POST(self) -> None:
        if urlparse(self.path).path != "/api/tips":
            self._json(404, {"ok": False, "error": "not found"})
            return
        try:
            length = int(self.headers.get("Content-Length") or 0)
            payload = json.loads(self.rfile.read(length) or b"{}")
            room = str(payload.get("room") or "")
            items = payload.get("items") or []
            if room not in ROOMS:
                self._json(400, {"ok": False, "error": "room 必须是 19 或 20"})
                return
            if payload.get("dryRun"):
                self._json(200, {"ok": True, "dryRun": True,
                                 "changes": diff_room(self.root, room, items)})
                return
            self._json(200, {"ok": True, **write_room(self.root, room, items)})
        except Exception as exc:  # noqa: BLE001
            self._json(500, {"ok": False, "error": str(exc)})


def main() -> int:
    parser = argparse.ArgumentParser(description="上课提示工作台")
    parser.add_argument("--root", type=Path, default=DEFAULT_ROOT)
    parser.add_argument("--port", type=int, default=8766)
    parser.add_argument("--no-browser", action="store_true")
    args = parser.parse_args()
    Handler.root = args.root
    server = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    url = f"http://127.0.0.1:{args.port}/"
    print(f"上课提示工作台：{url}")
    print(f"源包根目录：{args.root}")
    if not args.no_browser:
        try:
            webbrowser.open(url)
        except Exception:  # noqa: BLE001
            pass
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
