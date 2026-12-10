#!/usr/bin/env python3
"""把教室机备份的上课提示回填到对应班级的源包档案里。

背景：部署脚本用 robocopy /mir 把源包整份覆盖到教室机，所以源包必须携带**本班自己的**
上课提示；否则一次部署就会把 A 班的提示带到 B 班。教室端每次部署前会把原提示备份成
`tips-backup-<room>-<时间>.tips.json`，本工具就是把它读回去。

键约定（与 merge-class-tips.ps1 一致）：
    S|<科目 Guid>                 -> Subjects[guid].AttachedObjects[提示 Guid]
    T|<时间表 Guid>|<槽位序号>     -> TimeLayouts[layout].Layouts[index].AttachedObjects[提示 Guid]

用法：
    python tools/apply_tips_backup.py --room 20 \
        --tips "D:/工作区/CI-deploy-log/tips-backup-20-20261130-083730.tips.json" \
        --profile "D:/我的文档/教学喵喵包/ClassIsland-20/data/Profiles/YBH.json"
"""
from __future__ import annotations

import argparse
import json
import shutil
import sys
from datetime import datetime
from pathlib import Path

TIPS_GUID = "08f0d9c3-c770-4093-a3d0-02f3d90c24bc"
DEFAULT_ROOT = Path(r"D:\我的文档\教学喵喵包")


def load(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def apply_tips(profile: dict, tips: dict) -> tuple[int, list[str]]:
    keys = tips.get("Keys") or []
    values = tips.get("Tips") or []
    if len(keys) != len(values):
        raise SystemExit("备份文件 Keys 与 Tips 数量不一致")
    subjects = profile.get("Subjects") or {}
    layouts = profile.get("TimeLayouts") or {}
    applied = 0
    skipped: list[str] = []
    for key, tip in zip(keys, values):
        parts = key.split("|")
        if parts[0] == "S" and len(parts) == 2:
            target = subjects.get(parts[1])
            if target is None:
                skipped.append(key)
                continue
            target.setdefault("AttachedObjects", {})[TIPS_GUID] = tip
            applied += 1
        elif parts[0] == "T" and len(parts) == 3:
            layout = layouts.get(parts[1])
            index = int(parts[2])
            if layout is None or index >= len(layout.get("Layouts") or []):
                skipped.append(key)
                continue
            layout["Layouts"][index].setdefault("AttachedObjects", {})[TIPS_GUID] = tip
            applied += 1
        else:
            skipped.append(key)
    return applied, skipped


def main() -> int:
    parser = argparse.ArgumentParser(description="按班级回填上课提示备份")
    parser.add_argument("--room", required=True, choices=("19", "20"))
    parser.add_argument("--tips", type=Path, required=True, help="tips-backup-<room>-*.tips.json")
    parser.add_argument("--profile", type=Path, default=None)
    parser.add_argument("--no-backup", action="store_true")
    args = parser.parse_args()

    profile_path = args.profile or (DEFAULT_ROOT / f"ClassIsland-{args.room}" / "data" / "Profiles" / "YBH.json")
    if not profile_path.is_file():
        raise SystemExit(f"找不到档案：{profile_path}")
    tips = load(args.tips)
    room = str(tips.get("Room") or "")
    if room and room != args.room:
        raise SystemExit(f"备份属于 {room} 班，与 --room {args.room} 不符，已拒绝")

    profile = load(profile_path)
    if not args.no_backup:
        stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
        shutil.copy2(profile_path, profile_path.with_suffix(f".json.bak-tips-{stamp}"))
    applied, skipped = apply_tips(profile, tips)
    profile_path.write_text(json.dumps(profile, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({
        "room": args.room,
        "profile": str(profile_path),
        "applied": applied,
        "skipped": skipped,
    }, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    raise SystemExit(main())
