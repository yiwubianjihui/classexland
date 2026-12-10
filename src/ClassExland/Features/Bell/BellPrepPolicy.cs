namespace ClassExland.Features.Bell;

/// <summary>
/// 单节课预备铃提前量的统一策略：运行时时间轴、设置页表格、档案编辑器三处共用，
/// 避免「实际响 180 秒、界面显示 120 秒」这种不一致。
///
/// 规则（用户 2026-12-02 复核）：
///   · Fixed：用显式提前量（-1 = 无预备铃）；
///   · ByBreak：10 分钟课间→120 秒、15 分钟→180 秒；没有前一节课间、午休（≥60 分钟或
///     名称含午休）、间操、超出规则阈值 +5 分钟的长课间→无预备铃；
///   · Off：无预备铃。
/// </summary>
public static class BellPrepPolicy
{
    /// <summary>默认的「无预备铃」课间名称关键词；可在 bell-options.json 覆盖。</summary>
    public static readonly string[] DefaultNoPrepNames = { "午休", "间操" };

    /// <summary>
    /// 计算一节课的实际提前量。返回 <see cref="BellSettings.NoPrep"/> 表示不响预备铃。
    /// </summary>
    /// <param name="slotPrepSeconds">单节配置的提前量（Fixed 用；ByBreak 下仅作兜底）。</param>
    /// <param name="slotMode">单节模式；null 表示跟随全局。</param>
    /// <param name="defaultMode">全局默认模式。</param>
    /// <param name="afterBreak">本节之前是否是真正的课间（上一节已结束）。</param>
    /// <param name="breakLength">前一课间时长；没有则为 null。</param>
    /// <param name="breakName">前一课间名称（宿主 BreakName）。</param>
    /// <param name="rules">ByBreak 规则表。</param>
    public static int Resolve(
        int slotPrepSeconds,
        BellPrepMode? slotMode,
        BellPrepMode defaultMode,
        bool afterBreak,
        TimeSpan? breakLength,
        string? breakName,
        IReadOnlyList<BellBreakPrepRule>? rules,
        TimeSpan? breakStart = null,
        TimeSpan? breakEnd = null,
        IReadOnlyList<string>? noPrepNames = null,
        IReadOnlyList<string>? noPrepWindows = null,
        int lunchBreakMinutes = 60,
        int longBreakToleranceMinutes = 5)
    {
        var mode = slotMode ?? defaultMode;
        if (mode == BellPrepMode.Off) return BellSettings.NoPrep;

        if (mode == BellPrepMode.Fixed)
            return slotPrepSeconds < 0 ? BellSettings.NoPrep : slotPrepSeconds;

        // ByBreak：没有真正的前一课间就不触发。
        if (!afterBreak || breakLength is not { } length) return BellSettings.NoPrep;

        // 午休（名称或时长）、间操、显式时间窗：不设预备铃。
        if (length.TotalMinutes >= Math.Clamp(lunchBreakMinutes, 1, 600)) return BellSettings.NoPrep;
        if (!string.IsNullOrEmpty(breakName))
        {
            var names = noPrepNames ?? DefaultNoPrepNames;
            if (names.Any(n => !string.IsNullOrWhiteSpace(n) &&
                               breakName.Contains(n.Trim(), StringComparison.Ordinal)))
                return BellSettings.NoPrep;
        }
        if (MatchesWindow(breakStart, breakEnd, noPrepWindows)) return BellSettings.NoPrep;

        // 长课间（如 35 分钟晚间食）不能落到 15 分钟规则上。
        var maxThreshold = rules?
            .Where(r => r.BreakMinutes > 0 && r.PrepSeconds >= 0)
            .Select(r => (double)r.BreakMinutes)
            .DefaultIfEmpty(0)
            .Max() ?? 0;
        if (maxThreshold <= 0 ||
            length.TotalMinutes > maxThreshold + Math.Max(0, longBreakToleranceMinutes))
            return BellSettings.NoPrep;

        return BellBreakPrepRules.Resolve(length, rules);
    }

    /// <summary>课间是否精确落在某个「HH:mm-HH:mm」时间窗内。</summary>
    private static bool MatchesWindow(TimeSpan? start, TimeSpan? end, IReadOnlyList<string>? windows)
    {
        if (start is null || end is null || windows is null) return false;
        foreach (var raw in windows)
        {
            var text = (raw ?? "").Trim();
            var dash = text.IndexOf('-');
            if (dash <= 0) continue;
            if (!TimeSpan.TryParse(text[..dash].Trim(), out var windowStart)) continue;
            if (!TimeSpan.TryParse(text[(dash + 1)..].Trim(), out var windowEnd)) continue;
            if (start.Value == windowStart && end.Value == windowEnd) return true;
        }
        return false;
    }
    }
