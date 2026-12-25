using ClassExland.Contracts;

namespace ClassExland.Features.Bell;

/// <summary>时间线槽位类型。仅用于纯逻辑计算，不依赖宿主类型。</summary>
public enum BellSlotKind
{
    Class,
    Break
}

/// <summary>
/// 纯逻辑层的课表槽位。由 BellTimelineService 从宿主 TimeLayoutItem 转换而来。
/// </summary>
public sealed record BellSlot(
    string Id,
    TimeSpan Start,
    TimeSpan End,
    BellSlotKind Kind,
    int PrepSeconds,
    string? Subject,
    BellPrepMode? Mode = null,
    string? StableId = null,
    /// <summary>当天第几节（只数上课段，从 1 开始）；0 表示未知。</summary>
    int ClassIndex = 0,
    /// <summary>课间名称（宿主 TimeLayoutItem.BreakName），ByBreak 例外的语义依据。</summary>
    string? BreakName = null);

/// <summary>时间轴计算选项（纯逻辑，可单测）。</summary>
public sealed record BellTimelineOptions
{
    public int PrepSecondsDefault { get; init; } = 120;
    public int ClassEndDelaySeconds { get; init; } = 120;
    public int PreNoticeLeadSeconds { get; init; } = 60;
    /// <summary>10 分钟课间是否也生成预备铃前提醒；默认关闭。</summary>
    public bool EnablePreNoticeFor10MinuteBreaks { get; init; } = false;
    public PreNoticeOverflowPolicy PreNoticeOverflow { get; init; } = PreNoticeOverflowPolicy.ClipToMidpoint;
    public int MakeupWindowSeconds { get; init; } = 1800;

    /// <summary>默认预备铃模式。Fixed 保持旧行为；ByBreak 按课间时长；Off 全体无预备铃。</summary>
    public BellPrepMode PrepMode { get; init; } = BellPrepMode.Fixed;
    /// <summary>ByBreak 模式的规则表。</summary>
    public IReadOnlyList<BellBreakPrepRule>? BreakPrepRules { get; init; }

    /// <summary>第 N 节是否与下一节连堂（中间课间不放学）。null = 不启用连堂。</summary>
    public Func<int, bool>? ConsecutiveResolver { get; init; }
    /// <summary>第 N 节晚辅导的分段时刻；null = 这节不是晚辅导。</summary>
    public Func<int, TimeSpan?>? TutoringSplitResolver { get; init; }

    // ---- 普适化：无预备铃例外可由 bell-options.json 覆盖 ----
    /// <summary>名称包含这些词的课间之后不设预备铃（默认午休、间操）。</summary>
    public IReadOnlyList<string>? NoPrepBreakNames { get; init; } = BellPrepPolicy.DefaultNoPrepNames;
    /// <summary>这些 HH:mm-HH:mm 时间窗内的课间之后不设预备铃。</summary>
    public IReadOnlyList<string>? NoPrepBreakWindows { get; init; } = Array.Empty<string>();
    /// <summary>课间达到该分钟数视为午休。</summary>
    public int LunchBreakMinutes { get; init; } = 60;
    /// <summary>规则阈值之外还能容忍的分钟数。</summary>
    public int LongBreakToleranceMinutes { get; init; } = 5;
    /// <summary>没有预备铃的课是否提前静默切界面。</summary>
    public bool EnableClassPrepare { get; init; } = true;
    /// <summary>静默切界面的提前秒数。</summary>
    public int ClassPrepareLeadSeconds { get; init; } = 60;
    /// <summary>
    /// 无预备铃课间的静默切界面提前量覆盖，格式 <c>HH:mm-HH:mm=秒</c>（课间起止=提前秒数）。
    /// 未命中时使用 <see cref="ClassPrepareLeadSeconds"/>。例如 <c>14:15-14:30=180</c> 让间操后第一节 14:27 静默切界面。
    /// </summary>
    public IReadOnlyList<string>? ClassPrepareLeadWindows { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 预备铃时间轴的纯逻辑计算器。不引用任何宿主类型，可独立单元测试。
/// </summary>
public static class BellTimelineCalculator
{
    /// <summary>
    /// 当天最后一节课的槽位键（无上课段返回空串）。开始时刻最晚者胜出，同一时刻按结束时刻兜底，
    /// 不依赖课表顺序——手工录入的作息表偶尔会把最后一节写在中间。
    /// </summary>
    public static string LastClassSlotId(IReadOnlyList<BellSlot>? slots)
    {
        BellSlot? last = null;
        if (slots is null) return "";
        foreach (var slot in slots)
        {
            if (slot.Kind != BellSlotKind.Class) continue;
            if (last is null || slot.Start > last.Start
                || (slot.Start == last.Start && slot.End > last.End)) last = slot;
        }
        return last?.Id ?? "";
    }

    /// <summary>
    /// 下课铃是否属于「最后一节课之后」——决定放学后是显示已放学还是退回课间。
    /// 必须整键相等：槽位键形如 <c>{档案ID}|{开始}|{结束}</c>，只比开始时刻那段永远匹配不上。
    /// </summary>
    public static bool IsLastClassSlot(string lastClassSlotId, string? slotKey)
        => !string.IsNullOrEmpty(lastClassSlotId)
           && !string.IsNullOrEmpty(slotKey)
           && string.Equals(slotKey, lastClassSlotId, StringComparison.Ordinal);

    /// <summary>
    /// 根据当天课表槽位构建完整事件流，已应用边界裁剪与「下一节预备铃优先」规则。
    /// </summary>
    public static IReadOnlyList<BellMoment> Build(
        IReadOnlyList<BellSlot> slots,
        BellTimelineOptions options,
        DateTimeOffset day)
    {
        var result = new List<BellMoment>();
        if (slots == null || slots.Count == 0) return result;

        var lead = TimeSpan.FromSeconds(Math.Max(0, options.PreNoticeLeadSeconds));
        var endDelay = TimeSpan.FromSeconds(Math.Max(0, options.ClassEndDelaySeconds));
        // 只含课间的作息（监考日、活动日）里没有任何上课段，直接 Max() 会抛
        // InvalidOperationException，整条时间轴就建不出来。
        var classSlots = slots.Where(s => s.Kind == BellSlotKind.Class).ToList();
        var maxClassIndex = classSlots.Count == 0 ? 0 : classSlots.Max(s => s.ClassIndex);

        foreach (var slot in slots)
        {
            if (slot.Kind != BellSlotKind.Class) continue;

            // 连堂的第二段：中间课间不放学，因此不生成预备铃、预告和正式上课提示，
            // 只保留这一节真正的下课事件。状态因此一直停在「上课」。
            var isContinuation = slot.ClassIndex > 1 && options.ConsecutiveResolver?.Invoke(slot.ClassIndex - 1) == true;
            // 连堂课的第一段：下课事件换成「继续上课」提示，不用等 120 秒下课延迟。
            var isLinkedEnd = slot.ClassIndex < maxClassIndex && options.ConsecutiveResolver?.Invoke(slot.ClassIndex) == true;

            if (isContinuation)
            {
                // 三节及以上连堂的中间节：前一节连过来、还要再连下一节。它既不是真的下课，
                // 也不是新上课段的开始，只发一条「继续上课」让状态保持上课；绝不能生成
                // ClassEnd——连堂段没有 ClassOnNotice，下课保护无法压制它，会导致第二节
                // 下课铃误响。只有连堂链的末节才保留这一节真正的下课事件。
                if (isLinkedEnd)
                {
                    result.Add(new BellMoment(At(day, slot.End), BellMomentKind.ConsecutiveContinue,
                        slot.Id, slot.Subject, 0)
                    {
                        StableId = slot.StableId
                    });
                }
                else
                {
                    result.Add(new BellMoment(At(day, slot.End + endDelay), BellMomentKind.ClassEnd,
                        slot.Id, slot.Subject, 0)
                    {
                        StableId = slot.StableId
                    });
                }
                AddTutoringSplit(result, slot, options, day);
                continue;
            }

            // 前一节到底是什么：课间 = 真的"下课"过，上课 = 连续上课段。
            var previousBreak = slots
                .Where(s => s.Kind == BellSlotKind.Break && s.End <= slot.Start)
                .OrderByDescending(s => s.End)
                .FirstOrDefault();
            var previousClass = slots
                .Where(s => s.Kind == BellSlotKind.Class && s.End <= slot.Start && s.Id != slot.Id)
                .OrderByDescending(s => s.End)
                .FirstOrDefault();

            // 预备铃只在"前一节是课间"时响：连续上课段（如 07:00 与 07:05 两段连排）
            // 前面并没有下课，插一条预备铃会在上课中间突然响，语义也不对。
            // 必须是上一节课结束后、且持续时间为正的课间。零时长占位项不代表真正下课，
            // 也不能让更早的历史课间越过前一节课继续影响当前节次。
            var afterBreak = previousBreak != null &&
                             previousBreak.End > previousBreak.Start &&
                             (previousClass == null || previousBreak.Start >= previousClass.End);

            // 决定这一节的有效模式与提前量：单节覆盖 > 全局默认。
            // 与设置页表格、档案编辑器共用 BellPrepPolicy，保证显示与运行时一致。
            var prep = BellPrepPolicy.Resolve(
                slot.PrepSeconds,
                slot.Mode,
                options.PrepMode,
                afterBreak,
                previousBreak is null ? null : previousBreak.End - previousBreak.Start,
                previousBreak?.BreakName,
                options.BreakPrepRules,
                previousBreak?.Start,
                previousBreak?.End,
                options.NoPrepBreakNames,
                options.NoPrepBreakWindows,
                options.LunchBreakMinutes,
                options.LongBreakToleranceMinutes);

            if (prep == BellSettings.NoPrep)
            {
                // 无预备铃的节次：提前 lead 秒静默切界面（不响铃、不发通知）。
                // 只有该时刻不落在任何上课段里才生成——否则会在上一节还没下课时突然切界面
                // （如 07:40 早读与 08:00 第一节连排、连堂第二段）。
                if (options.EnableClassPrepare)
                {
                    var prepareLead = ResolveClassPrepareLead(options, previousBreak);
                    var prepareAt = slot.Start - TimeSpan.FromSeconds(Math.Max(0, prepareLead));
                    var insideClass = slots.Any(s =>
                        s.Kind == BellSlotKind.Class && s.Start <= prepareAt && prepareAt < s.End);
                    if (!insideClass)
                    {
                        result.Add(new BellMoment(At(day, prepareAt), BellMomentKind.ClassPrepare,
                            slot.Id, slot.Subject, 0)
                        {
                            StableId = slot.StableId
                        });
                    }
                }

                // 仍然生成"正式上课"事件——界面必须照常切到上课状态。
                result.Add(new BellMoment(At(day, slot.Start), BellMomentKind.ClassOnNotice,
                    slot.Id, slot.Subject, 0)
                {
                    StableId = slot.StableId
                });
                if (isLinkedEnd)
                {
                    result.Add(new BellMoment(At(day, slot.End), BellMomentKind.ConsecutiveContinue,
                        slot.Id, slot.Subject, 0)
                    {
                        StableId = slot.StableId
                    });
                }
                else
                {
                    result.Add(new BellMoment(At(day, slot.End + endDelay), BellMomentKind.ClassEnd,
                        slot.Id, slot.Subject, 0)
                    {
                        StableId = slot.StableId
                    });
                }
                AddTutoringSplit(result, slot, options, day);
                continue;
            }

            var prepSpan = TimeSpan.FromSeconds(prep);
            var noticeAt = slot.Start - prepSpan - lead;

            if (afterBreak)
            {
                var isTenMinuteBreak = previousBreak!.End - previousBreak.Start == TimeSpan.FromMinutes(10);
                var addNotice = !isTenMinuteBreak || options.EnablePreNoticeFor10MinuteBreaks;
                if (addNotice && noticeAt < previousBreak.Start)
                {
                    switch (options.PreNoticeOverflow)
                    {
                        case PreNoticeOverflowPolicy.Skip:
                            addNotice = false;
                            break;
                        case PreNoticeOverflowPolicy.ClipToMidpoint:
                            noticeAt = previousBreak.Start +
                                       TimeSpan.FromTicks((previousBreak.End - previousBreak.Start).Ticks / 2);
                            break;
                        // Keep: 保持原值
                    }
                }

                if (addNotice)
                {
                    result.Add(new BellMoment(At(day, noticeAt), BellMomentKind.PreClassNotice,
                        slot.Id, slot.Subject, prep)
                    {
                        StableId = slot.StableId
                    });
                }

                result.Add(new BellMoment(At(day, slot.Start - prepSpan), BellMomentKind.PrepareBell,
                    slot.Id, slot.Subject, prep)
                {
                    StableId = slot.StableId
                });
            }

            result.Add(new BellMoment(At(day, slot.Start), BellMomentKind.ClassOnNotice,
                slot.Id, slot.Subject, prep)
            {
                StableId = slot.StableId
            });
            if (isLinkedEnd)
            {
                result.Add(new BellMoment(At(day, slot.End), BellMomentKind.ConsecutiveContinue,
                    slot.Id, slot.Subject, prep)
                {
                    StableId = slot.StableId
                });
            }
            else
            {
                result.Add(new BellMoment(At(day, slot.End + endDelay), BellMomentKind.ClassEnd,
                    slot.Id, slot.Subject, prep)
                {
                    StableId = slot.StableId
                });
            }
            AddTutoringSplit(result, slot, options, day);
        }

        result.Sort(static (a, b) =>
        {
            var c = a.At.CompareTo(b.At);
            return c != 0 ? c : ((int)a.Kind).CompareTo((int)b.Kind);
        });

        // 下课保护只应覆盖真正的课间。下一节预备铃或正式上课在保护窗口内到达时，
        // 压制上一节延迟 ClassEnd。正式上课也必须参与：连续第二段无预备铃时，否则
        // 会在正在上课的节次开始时把状态切成 Breaking。
        var supersedingMoments = result
            .Where(m => m.Kind is BellMomentKind.PrepareBell or BellMomentKind.ClassOnNotice)
            .ToList();
        var classEnds = result.Where(m => m.Kind == BellMomentKind.ClassEnd).ToList();
        foreach (var end in classEnds)
        {
            var endSlot = slots.FirstOrDefault(s => s.Id == end.TimeLayoutItemId);
            if (endSlot == null) continue;

            var superseded = supersedingMoments.Any(moment =>
                moment.TimeLayoutItemId != end.TimeLayoutItemId &&
                moment.At <= end.At &&
                slots.Any(s => s.Id == moment.TimeLayoutItemId &&
                               s.Kind == BellSlotKind.Class &&
                               s.Start >= endSlot.End));

            if (superseded) result.Remove(end);
        }

        return result;
    }

    /// <summary>解析无预备铃课间的静默切界面提前量：先匹配时间窗覆盖，再回退全局默认。</summary>
    private static int ResolveClassPrepareLead(BellTimelineOptions options, BellSlot? previousBreak)
    {
        var fallback = Math.Max(0, options.ClassPrepareLeadSeconds);
        if (previousBreak is null || options.ClassPrepareLeadWindows is not { Count: > 0 }) return fallback;
        foreach (var raw in options.ClassPrepareLeadWindows)
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0) continue;
            var eq = text.LastIndexOf('=');
            if (eq <= 0) continue;
            if (!int.TryParse(text[(eq + 1)..].Trim(), out var lead)) continue;
            var range = text[..eq].Trim();
            var dash = range.IndexOf('-');
            if (dash <= 0) continue;
            if (!TimeSpan.TryParse(range[..dash].Trim(), out var start)) continue;
            if (!TimeSpan.TryParse(range[(dash + 1)..].Trim(), out var end)) continue;
            if (previousBreak.Start == start && previousBreak.End == end) return Math.Max(0, lead);
        }
        return fallback;
    }

    private static void AddTutoringSplit(List<BellMoment> result, BellSlot slot, BellTimelineOptions options,
        DateTimeOffset day)
    {
        if (options.TutoringSplitResolver?.Invoke(slot.ClassIndex) is not { } split) return;
        // 分段点必须落在这一节内部，否则配置错误，宁可不提示也不要打乱时间线。
        if (split <= slot.Start || split >= slot.End) return;
        result.Add(new BellMoment(At(day, split), BellMomentKind.TutoringSplit,
            slot.Id, slot.Subject, 0)
        {
            StableId = slot.StableId
        });
    }

    /// <summary>
    /// 启动补发：在补发窗口内，取最近一个已经过去的事件（只补一条）。
    /// </summary>
    public static BellMoment? FindMakeup(
        IReadOnlyList<BellMoment> moments,
        DateTimeOffset now,
        TimeSpan makeupWindow)
    {
        var from = now - makeupWindow;
        return moments
            .Where(m => m.At <= now && m.At >= from)
            .OrderByDescending(m => m.At)
            .FirstOrDefault();
    }

    /// <summary>取当前时刻之后的下一条事件。</summary>
    public static BellMoment? NextAfter(IReadOnlyList<BellMoment> moments, DateTimeOffset now) =>
        moments.Where(m => m.At > now).OrderBy(m => m.At).FirstOrDefault();

    private static DateTimeOffset At(DateTimeOffset day, TimeSpan timeOfDay) =>
        new(day.DateTime.Date.Add(timeOfDay), day.Offset);
}
