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
    ("15:10:00", "15:15:00"),
    ("21:30:00", "21:35:00"),
    ("17:10:00", "17:45:00"),
}
REMOTE_COMPONENT_ID = "C4F2A8B1-9D37-4E6A-8B15-2F70D9A3C6E4"
COUNTDOWN_COMPONENT_ID = "d51b6f4c-7a2e-4d69-9f3b-6c8a1e5d47a2"
SCHEDULE_COMPONENT_ID = "1db2017d-e374-4bc6-9d57-0b4adf03a6b8"

BUILTIN_SOUNDS = {
    "builtin:我和我的祖国", "builtin:春日影", "builtin:兰亭序", "builtin:冬（维瓦尔第）",
    "builtin:晨曲", "builtin:晴天", "builtin:书店女孩", "builtin:月茶会", "builtin:江南",
    "builtin:爱在西元前", "builtin:相遇天使", "builtin:轻飘飘时间", "builtin:雨（久石让）",
}
# 与运行时 BellTimelineCalculator.LunchBreakMinimum 一致：课间达到 60 分钟即视为午休。
LUNCH_BREAK_MINUTES = 60


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def seconds(value: str) -> int:
    parsed = datetime.strptime(value, "%H:%M:%S")
    return parsed.hour * 3600 + parsed.minute * 60 + parsed.second


def break_prep_seconds(break_minutes: int | None, break_name: str) -> int | None:
    """ByBreak 模式下的提前量：10 分钟→120、15 分钟→180，其余时长与午休/间操不设预备铃。

    与运行时 BellPrepPolicy.Resolve（Features/Bell/BellPrepPolicy.cs）的例外一致：课间 ≥ 60 分钟或名称含
    「午休」「间操」→ 无预备铃；此处再按 2026-12-02 规则把 10/15 之外的时长（如 35 分钟的
    晚间食）也视为无预备铃。
    """
    if break_minutes is None or break_minutes >= LUNCH_BREAK_MINUTES:
        return None
    if "午休" in break_name or "间操" in break_name or "眼保健操" in break_name:
        return None
    if break_minutes == 10:
        return 120
    if break_minutes == 15:
        return 180
    return None


def previous_context(slots: list[dict], index: int) -> tuple[dict | None, dict | None]:
    """取 index 之前「结束时间不晚于本节开始」的最后一个课间与最后一个上课段。

    与运行时 BellTimelineCalculator 的 previousBreak / previousClass 语义一致，
    因此 TimeType=2 的分割线不会挡住更早的真实课间（旧实现用 slots[index-1] 会漏判）。
    """
    start = seconds(slots[index]["StartTime"])
    breaks = [slot for slot in slots[:index]
              if slot.get("TimeType") == 1 and slot.get("EndTime") and seconds(slot["EndTime"]) <= start]
    classes = [slot for slot in slots[:index]
               if slot.get("TimeType") == 0 and slot.get("EndTime") and seconds(slot["EndTime"]) <= start]
    latest_break = max(breaks, key=lambda slot: seconds(slot["EndTime"]), default=None)
    latest_class = max(classes, key=lambda slot: seconds(slot["EndTime"]), default=None)
    return latest_break, latest_class


def effective_prep(slot: dict, options: dict, break_minutes: int | None,
                   break_name: str) -> int | None:
    attached = (slot.get("AttachedObjects") or {}).get(BELL_GUID) or {}
    if attached.get("IsAttachSettingsEnabled") is False:
        return None
    mode = attached.get("prepMode")
    if mode is None:
        mode = 1 if options.get("DefaultPrepMode") == "ByBreak" else 0
    if mode == 2:
        return None
    if mode == 1:
        if break_minutes is None or break_minutes >= LUNCH_BREAK_MINUTES:
            return None
        if "午休" in break_name or "间操" in break_name:
            return None
        rule = next((rule for rule in options.get("BreakPrepRules", [])
                     if int(rule.get("breakMinutes", 0)) == break_minutes), None)
        return int(rule["prepSeconds"]) if rule else None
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
    saturday_layouts = [item for item in profile.get("TimeLayouts", {}).values() if item.get("Name") == "周六"]
    if len(saturday_layouts) != 1:
        errors.append(f"周六时间布局数量={len(saturday_layouts)}")
        saturday_slots = []
    else:
        saturday_slots = saturday_layouts[0].get("Layouts") or []
        saturday_class = next((slot for slot in saturday_slots
                               if slot.get("StartTime") == "11:30:00" and slot.get("TimeType") == 0), None)
        saturday_lunch = next((slot for slot in saturday_slots
                               if slot.get("StartTime") == "12:12:00" and slot.get("TimeType") == 1), None)
        saturday_divider = next((slot for slot in saturday_slots
                                 if slot.get("StartTime") == "12:12:00" and slot.get("TimeType") == 2), None)
        saturday_last = next((slot for slot in saturday_slots
                              if slot.get("StartTime") == "15:05:00" and slot.get("TimeType") == 0), None)
        if not saturday_class or saturday_class.get("EndTime") != "12:12:00":
            errors.append("周六 11:30 上课段应于 12:12 结束")
        if not saturday_lunch or saturday_lunch.get("EndTime") != "13:25:00":
            errors.append("周六午休应为 12:12-13:25")
        if not saturday_divider or saturday_divider.get("EndTime") != "12:12:00":
            errors.append("周六 12:12 分割线应位于 12:12")
        if not saturday_last or saturday_last.get("EndTime") != "17:02:00":
            errors.append("周六最后一段应保持 17:02 结束")

    # 铃声：所有预备铃静音；只有 19 班在预备铃前 60 秒播预告音（含 10 分钟课间）。
    plugin_dir = data / "Config" / "Plugins" / "yibianhui.classexland"
    if options.get("EnableBellSound") is not False:
        errors.append("预备铃不应播放音频（EnableBellSound=false）")
    pre_notice_on = bool(options.get("PreNoticeSoundEnabled"))
    if room == "19":
        if not pre_notice_on:
            errors.append("19 班应启用预备铃前提示音（PreNoticeSoundEnabled=true）")
        if options.get("EnablePreNoticeFor10MinuteBreaks") is not True:
            errors.append("19 班 10 分钟课间也应有预备铃前提示音（EnablePreNoticeFor10MinuteBreaks=true）")
        if int(options.get("PreNoticeLeadSeconds", 0)) != 60:
            errors.append("预备铃前提示音应提前 60 秒（PreNoticeLeadSeconds=60）")
    if room == "20":
        if pre_notice_on:
            errors.append("20 班不应启用预备铃前提示音（PreNoticeSoundEnabled=false）")
        if options.get("EnablePreNoticeFor10MinuteBreaks") is not False:
            errors.append("20 班 10 分钟课间提示音应保持关闭（EnablePreNoticeFor10MinuteBreaks=false）")
    if pre_notice_on:
        rel = (options.get("PreNoticeSoundPath") or "").strip()
        if not rel:
            errors.append("PreNoticeSoundPath 为空，无法播放预备铃提示音")
        elif rel in BUILTIN_SOUNDS:
            pass
        elif not (plugin_dir / rel).exists():
            errors.append(f"预备铃提示音文件不存在：{rel}")

    slots = layouts[0].get("Layouts") or []
    eye = next((slot for slot in slots if slot.get("StartTime") == "15:10:00"), None)
    afternoon_break = next((slot for slot in slots if slot.get("StartTime") == "15:15:00"), None)
    if not eye or eye.get("EndTime") != "15:15:00" or eye.get("TimeType") != 1 or eye.get("BreakName") != "眼保健操":
        errors.append("平日 15:10-15:15 应为眼保健操课间")
    if not afternoon_break or afternoon_break.get("EndTime") != "15:25:00" or afternoon_break.get("TimeType") != 1 or afternoon_break.get("BreakName") != "课间":
        errors.append("平日 15:15-15:25 应为课间")
    if "眼保健操" not in (options.get("NoPrepBreakNames") or []):
        errors.append("NoPrepBreakNames 应包含眼保健操")
    if room == "19" and (options.get("PreNoticeSoundPath") or "").strip() != "builtin:晴天":
        errors.append("19 班预备铃前提示音应使用内置铃声 builtin:晴天")

    for index, slot in enumerate(slots):
        if slot.get("TimeType") != 0:
            continue
        previous_break, previous_class = previous_context(slots, index)
        # 与运行时一致：课间时长为正，且课间开始不早于前一节课结束（没有更早的上课段时免检）。
        after_break = bool(
            previous_break
            and seconds(previous_break["EndTime"]) > seconds(previous_break["StartTime"])
            and (previous_class is None
                 or seconds(previous_break["StartTime"]) >= seconds(previous_class["EndTime"]))
        )
        break_minutes = None
        if after_break:
            break_minutes = (seconds(previous_break["EndTime"]) - seconds(previous_break["StartTime"])) // 60
        break_key = (previous_break.get("StartTime"), previous_break.get("EndTime")) if after_break else None
        break_name = str(previous_break.get("BreakName") or "") if after_break else ""
        no_prep = not after_break or break_key in NO_PREP_BREAKS
        expected = None if no_prep else break_prep_seconds(break_minutes, break_name)
        actual = effective_prep(slot, options, break_minutes, break_name)
        ok = actual == expected
        checks.append({
            "slot": index,
            "start": slot.get("StartTime"),
            "end": slot.get("EndTime"),
            "break": f"{previous_break.get('StartTime')}-{previous_break.get('EndTime')}" if after_break else None,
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
    if not dinner or dinner.get("StartTime") != "17:05:00" or dinner.get("EndTime") != "17:45:00":
        errors.append("晚间食界面切换应为 17:05-17:45")
    dinner_target = (layout_config.get("Targets", {}) or {}).get("晚间食", {}) or {}
    if dinner and dinner_target.get("ComponentConfig") != "dinnerbreak":
        errors.append("晚间食应使用带课节倒计时的 dinnerbreak 布局")
    if dinner_target.get("Anchors"):
        errors.append("晚间食目标仍保留会提前切换的锚点")
    dinner_layout = read_json(data / "Config" / "ComponentLayouts" / "dinnerbreak.json")
    visible_countdowns = 0
    total_countdowns = 0
    for line in dinner_layout.get("Lines", []):
        children = line.get("Children", [])
        ids = [(child.get("Id") or "").lower() for child in children]
        total_countdowns += ids.count(COUNTDOWN_COMPONENT_ID)
        if not line.get("IsVisible", True) or SCHEDULE_COMPONENT_ID not in ids:
            continue
        visible_countdowns += sum(
            component_id == COUNTDOWN_COMPONENT_ID
            and index > ids.index(SCHEDULE_COMPONENT_ID)
            and children[index].get("HorizontalAlignment") == 2
            and not children[index].get("HideOnRule")
            for index, component_id in enumerate(ids)
        )
    if (visible_countdowns, total_countdowns) != (1, 1):
        errors.append("晚间食布局应在课表同一行右侧放置一个启用的整课节倒计时")

    if room == "19":
        groups = profile.get("ClassPlanGroups", {})
        plans = [
            (plan, slots_by_layout)
            for plan in profile.get("ClassPlans", {}).values()
            if groups.get(plan.get("AssociatedGroup"), {}).get("Name") == "志成十九"
            and plan.get("IsEnabled")
            and (slots_by_layout := profile.get("TimeLayouts", {}).get(plan.get("TimeLayoutId"), {})).get("Name") == "周六"
        ]
        if len(plans) != 1:
            errors.append(f"志成十九应有一份启用的周六课表，实际 {len(plans)} 份")
        else:
            plan, saturday = plans[0]
            class_slots = [slot for slot in saturday.get("Layouts", []) if slot.get("TimeType") == 0]
            classes = plan.get("Classes", [])
            subjects = profile.get("Subjects", {})
            by_start = {
                slot["StartTime"]: subjects.get(lesson.get("SubjectId"), {}).get("Name")
                for slot, lesson in zip(class_slots, classes)
            }
            expected = {"10:40:00": "数学", "13:25:00": "英语"}
            if len(class_slots) != len(classes) or any(by_start.get(start) != name for start, name in expected.items()):
                errors.append("志成十九周六应为 10:40 数学、13:25 英语")

    delay = int(options.get("ClassEndDelaySeconds", 0))
    for end, expected in (("11:57:00", "11:59:00"), ("22:17:00", "22:19:00")):
        matches = [slot for slot in slots if slot.get("TimeType") == 0 and slot.get("EndTime") == end]
        actual = (datetime.strptime(end, "%H:%M:%S") + timedelta(seconds=delay)).strftime("%H:%M:%S")
        if len(matches) != 1 or delay != 120 or actual != expected:
            errors.append(
                f"{end} 放学边界校验失败：结束于该时刻的上课段 {len(matches)} 个，"
                f"delay={delay}, actual={actual}, expected={expected}"
            )

    # 摇人：蓝色遮罩 3 秒 + 横幅 5 秒，文案模板使用当前配置字段。
    lucky = read_json(plugin_dir / "lucky.json")
    if not lucky.get("Enabled"):
        errors.append("lucky.json Enabled 应为 true")
    if int(lucky.get("MaskDurationSeconds", 0)) != 3:
        errors.append("幸运摇人遮罩时长应为 3 秒")
    if int(lucky.get("OverlayDurationSeconds", 0)) != 5:
        errors.append("幸运摇人横幅时长应为 5 秒")
    if (lucky.get("OverlayTemplate") or "").strip() != "抽到了：{names}":
        errors.append("幸运摇人横幅模板应为「抽到了：{names}」")
    for legacy in ("MessageTemplate", "MaskTitle"):
        if legacy in lucky:
            errors.append(f"lucky.json 仍使用旧字段 {legacy}，会被插件忽略")

    # 预备铃时序配置：模式与分段规则必须与规则表一致。
    if options.get("DefaultPrepMode") != "ByBreak":
        errors.append("DefaultPrepMode 应为 ByBreak")
    rules = {(int(r.get("breakMinutes", -1)), int(r.get("prepSeconds", -1))) for r in options.get("BreakPrepRules") or []}
    if rules != {(10, 120), (15, 180)}:
        errors.append(f"BreakPrepRules 应为 10→120 / 15→180，实际 {sorted(rules)}")

    # bell.json 的周六条目 ID 必须跟 Profile 的 12:12 / 17:02 对齐。
    bell_entries = read_json(plugin_dir / "bell.json")
    sat_ends = {s.get("StartTime"): s.get("EndTime") for s in saturday_slots if s.get("TimeType") == 0}
    if bell_entries:
        for start, expected_end in (("11:30:00", "12:12:00"), ("15:05:00", "17:02:00")):
            matched = [b for b in bell_entries if str(b.get("id", "")).startswith(
                "b2ad8725-be3f-47ac-b9d9-e5121118695f|" + start + "|")]
            if sat_ends.get(start) != expected_end or len(matched) != 1 or not str(
                    matched[0].get("id", "")).endswith("|" + expected_end):
                errors.append(f"bell.json 周六 {start[:5]} 条目应结束于 {expected_end[:5]}")
    # 远程同步状态组件：上课与下课布局都要有，且必须在第一行右侧（HorizontalAlignment=2）。
    for name in ("Default.json", "offclass.json"):
        component_path = data / "Config" / "ComponentLayouts" / name
        if not component_path.exists():
            errors.append(f"缺少组件布局 {name}")
            continue
        tree = read_json(component_path)
        matches = [c for c in tree["Lines"][0].get("Children", [])
                   if str(c.get("Id", "")).upper() == REMOTE_COMPONENT_ID]
        if len(matches) != 1:
            errors.append(f"{name} 的远程同步状态组件应作为第一行顶层子项且仅出现一次")
            continue
        node = matches[0]
        if node.get("HorizontalAlignment") != 2:
            errors.append(f"{name} 的远程同步状态组件应右对齐（HorizontalAlignment=2）")
        if int(node.get("FixedWidth", 0)) != 80 or not node.get("IsFixedWidthEnabled"):
            errors.append(f"{name} 的远程同步状态组件固定宽度应为 80")

    offclass_layout = read_json(data / "Config" / "ComponentLayouts" / "offclass.json")
    duty_line = next((line for line in offclass_layout.get("Lines", [])
                      if any(str(c.get("Id", "")).upper() == "B4E8A1C7-6D23-4F90-A5B1-3C7D9E2F4A08"
                             for c in line.get("Children", []))), None)
    if duty_line is None:
        errors.append("下课布局缺少值日行")
    else:
        duty_rules = (((duty_line.get("HidingRules") or {}).get("Groups") or [{}])[0].get("Rules") or [])
        if not any(r.get("Id") == "yibianhui.duty.hasPerson" and r.get("IsReversed") is True for r in duty_rules):
            errors.append("值日行缺少「无人时隐藏」规则 yibianhui.duty.hasPerson(IsReversed=true)")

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
