#!/usr/bin/env python3
from __future__ import annotations

import argparse
import json
import sys
from datetime import datetime, timedelta
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

BELL_GUID = "a7e3c1b4-6d52-4f08-9c31-8b0e5a2d7f64"
NO_PREP_BREAKS = {
    ("14:15:00", "14:30:00"),
    ("21:30:00", "21:35:00"),
    ("17:05:00", "17:45:00"),
}


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def seconds(value: str) -> int:
    parsed = datetime.strptime(value, "%H:%M:%S")
    return parsed.hour * 3600 + parsed.minute * 60 + parsed.second


def effective_prep(slot: dict, options: dict, break_minutes: int | None) -> int | None:
    attached = (slot.get("AttachedObjects") or {}).get(BELL_GUID) or {}
    if attached.get("IsAttachSettingsEnabled") is False:
        return None
    mode = attached.get("prepMode")
    if mode is None:
        mode = 1 if options.get("DefaultPrepMode") == "ByBreak" else 0
    if mode == 2:
        return None
    if mode == 1:
        if break_minutes is None:
            return None
        matches = [
            rule for rule in options.get("BreakPrepRules", [])
            if break_minutes + 0.001 >= float(rule.get("breakMinutes", 0))
        ]
        if not matches:
            return None
        return int(max(matches, key=lambda rule: float(rule["breakMinutes"]))["prepSeconds"])
    return int(attached.get("prepSeconds", options.get("DefaultPrepSeconds", 120)))


def verify_room(root: Path, room: str) -> dict:
    data = root / f"ClassIsland-{room}" / "data"
    profile = read_json(data / "Profiles" / "YBH.json")
    options = read_json(data / "Config" / "Plugins" / "yibianhui.classexland" / "bell-options.json")
    layout_config = read_json(data / "Config" / "Plugins" / "yibianhui.classexland" / "layout.json")
    layouts = [item for item in profile.get("TimeLayouts", {}).values() if item.get("Name") == "平日"]
    errors: list[str] = []
    checks: list[dict] = []
    if len(layouts) != 1:
        return {"room": room, "ok": False, "errors": [f"平日时间布局数量={len(layouts)}"], "checks": []}

    # 预备铃前 60 秒提示音：19 班开、20 班关；启用时音频文件必须真实存在。
    plugin_dir = data / "Config" / "Plugins" / "yibianhui.classexland"
    pre_notice_on = bool(options.get("PreNoticeSoundEnabled"))
    if room == "19" and not pre_notice_on:
        errors.append("19 班应启用预备铃前提示音（PreNoticeSoundEnabled=true）")
    if room == "20" and pre_notice_on:
        errors.append("20 班不应启用预备铃前提示音（PreNoticeSoundEnabled=false）")
    if pre_notice_on:
        rel = (options.get("PreNoticeSoundPath") or "").strip()
        if not rel:
            errors.append("PreNoticeSoundPath 为空，无法播放预备铃提示音")
        elif not (plugin_dir / rel).exists():
            errors.append(f"预备铃提示音文件不存在：{rel}")

    slots = layouts[0].get("Layouts") or []
    for index, slot in enumerate(slots):
        if slot.get("TimeType") != 0:
            continue
        previous = slots[index - 1] if index else None
        adjacent_break = bool(
            previous
            and previous.get("TimeType") == 1
            and previous.get("EndTime") == slot.get("StartTime")
            and seconds(previous["EndTime"]) > seconds(previous["StartTime"])
        )
        break_minutes = None
        if adjacent_break:
            break_minutes = (seconds(previous["EndTime"]) - seconds(previous["StartTime"])) // 60
        break_key = (previous.get("StartTime"), previous.get("EndTime")) if adjacent_break else None
        break_name = str(previous.get("BreakName") or "") if adjacent_break else ""
        no_prep = not adjacent_break or break_key in NO_PREP_BREAKS or "午休" in break_name
        expected = None if no_prep else (120 if break_minutes == 10 else 180 if break_minutes == 15 else None)
        actual = effective_prep(slot, options, break_minutes)
        ok = actual == expected
        checks.append({
            "slot": index,
            "start": slot.get("StartTime"),
            "end": slot.get("EndTime"),
            "break": f"{previous.get('StartTime')}-{previous.get('EndTime')}" if adjacent_break else None,
            "breakName": break_name,
            "expectedPrepSeconds": expected,
            "actualPrepSeconds": actual,
            "ok": ok,
        })
        if not ok:
            errors.append(
                f"{slot.get('StartTime')}-{slot.get('EndTime')} 预备铃应为 {expected}，实际 {actual}"
            )

    slot_1015 = next((slot for slot in slots if slot.get("StartTime") == "10:15:00"), None)
    if not slot_1015 or (slot_1015.get("BreakName") or "") != "":
        errors.append("10:15-10:30 课间名应为空（2026-12-01 起去掉“课间”字样）")

    # 连堂与晚辅导：周二第 5、6 节（两节数学）连堂；平日第 12 节、周六第 8 节为晚辅导。
    flow_path = data / "Config" / "Plugins" / "yibianhui.classexland" / "class-flow.json"
    if not flow_path.exists():
        errors.append("缺少 class-flow.json")
    else:
        flow = read_json(flow_path)
        if not flow.get("Enabled"):
            errors.append("class-flow.json Enabled 应为 true")
        links = {(int(item.get("Weekday", -1)), int(item.get("ClassIndex", 0)))
                 for item in flow.get("ConsecutiveLinks") or []}
        if (2, 5) not in links:
            errors.append("缺少周二第 5 节连堂配置（第 5、6 节两节数学）")
        tutoring = {(int(item.get("Weekday", -1)), int(item.get("ClassIndex", 0))): item.get("SplitTime")
                    for item in flow.get("TutoringBlocks") or []}
        for weekday in (1, 2, 3, 4, 5):
            if tutoring.get((weekday, 12)) != "19:00":
                errors.append(f"平日（周{weekday}）第 12 节晚辅导分段应为 19:00")
        if tutoring.get((6, 8)) != "16:20":
            errors.append("周六第 8 节晚辅导分段应为 16:20")

    activity_path = data / "Config" / "Plugins" / "yibianhui.classexland" / "activity-options.json"
    if activity_path.exists():
        activity = read_json(activity_path)
        if not activity.get("EnableAdvanceNotice") or int(activity.get("AdvanceMinutes", 0)) != 10:
            errors.append("特殊活动应开启提前 10 分钟提醒")

    if layout_config.get("ClassScale") != 0.75:
        errors.append(f"ClassScale 应为 0.75，实际 {layout_config.get('ClassScale')}")
    if layout_config.get("PrepareLayoutSwitchLeadSeconds") != 60:
        errors.append(
            "PrepareLayoutSwitchLeadSeconds 应为 60，实际 "
            f"{layout_config.get('PrepareLayoutSwitchLeadSeconds')}"
        )
    dinner = next((rule for rule in layout_config.get("TimeRules", []) if rule.get("Name") == "晚间食"), None)
    if not dinner or dinner.get("StartTime") != "17:10:00" or dinner.get("EndTime") != "17:45:00":
        errors.append("晚间食界面切换应为 17:10-17:45")
    if dinner and (layout_config.get("Targets", {}).get("晚间食", {}).get("Anchors")):
        errors.append("晚间食目标仍保留会在 17:05 提前切换的锚点")

    delay = int(options.get("ClassEndDelaySeconds", 0))
    for end, expected in (("11:55:00", "11:57:00"), ("22:15:00", "22:17:00")):
        matches = [slot for slot in slots if slot.get("TimeType") == 0 and slot.get("EndTime") == end]
        actual = (datetime.strptime(end, "%H:%M:%S") + timedelta(seconds=delay)).strftime("%H:%M:%S")
        if len(matches) != 1 or delay != 120 or actual != expected:
            errors.append(f"{end} 放学边界校验失败：delay={delay}, actual={actual}, expected={expected}")

    return {"room": room, "ok": not errors, "errors": errors, "checks": checks}


def main() -> int:
    parser = argparse.ArgumentParser(description="校验 ClassIsland-19/20 的预备铃、时间切换与上课缩放")
    parser.add_argument("--root", type=Path, default=Path(r"D:\我的文档\教学喵喵包"))
    args = parser.parse_args()
    report = {"root": str(args.root), "rooms": [verify_room(args.root, room) for room in ("19", "20")]}
    report["ok"] = all(room["ok"] for room in report["rooms"])
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
