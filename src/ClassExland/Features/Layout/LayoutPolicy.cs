using ClassExland.Contracts;

namespace ClassExland.Features.Layout;

public readonly record struct LayoutCommandTarget(bool Ok, string Target, string Error)
{
    public static LayoutCommandTarget Invalid(string error) => new(false, "", error);
}

/// <summary>
/// 布局选择的纯逻辑：手动 class/break 高于命名锚点，锚点高于 class/break 兜底。
/// 不读写配置、不触碰宿主，供模块、命令预览与测试共用。
/// </summary>
public static class LayoutPolicy
{
    public static bool IsBuiltInTarget(string? target)
        => string.Equals(target?.Trim(), "class", StringComparison.OrdinalIgnoreCase)
           || string.Equals(target?.Trim(), "break", StringComparison.OrdinalIgnoreCase);

    public static bool IsStableAnchor(string? anchor)
    {
        var text = (anchor ?? "").Trim();
        var separator = text.IndexOf(':');
        if (separator < 0) return false;
        var kind = text[..separator];
        if (!kind.Equals("class", StringComparison.OrdinalIgnoreCase)
            && !kind.Equals("break", StringComparison.OrdinalIgnoreCase)) return false;

        var value = text[(separator + 1)..];
        var slotSeparator = value.IndexOf("|slot:", StringComparison.OrdinalIgnoreCase);
        if (slotSeparator < 0 || !Guid.TryParseExact(value[..slotSeparator], "D", out _)) return false;
        var slotText = value[(slotSeparator + 6)..];
        return slotText.Length > 0 && slotText.All(char.IsAsciiDigit) && int.TryParse(slotText, out var slot) && slot >= 0;
    }

    /// <summary>匹配稳定 Id；重复锚点由 Sanitize 清理，这里按名称排序保证结果确定。</summary>
    public static string? MatchAnchor(LayoutConfig config, string? stableId)
    {
        if (string.IsNullOrWhiteSpace(stableId)) return null;
        foreach (var pair in config.Targets.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (pair.Value.Anchors.Any(anchor =>
                    string.Equals(anchor, stableId.Trim(), StringComparison.OrdinalIgnoreCase)))
                return pair.Key;
        }
        return null;
    }

    /// <summary>
    /// 自动选择：当前时间规则 &gt; 提前开课窗口/当前锚点 &gt; 按状态兜底。None 或未知状态不做选择。
    /// 提前窗口使用实际预备铃时刻，仍服从时间规则与命名锚点优先级。
    /// </summary>
    public static string? ResolveAutomaticTarget(
        LayoutConfig config,
        VirtualTimeState state,
        string? stableId,
        DateTimeOffset now,
        BellMoment? nextPrepareBell = null)
    {
        var scheduled = ResolveTimeRule(config, now);
        if (scheduled is not null) return scheduled;

        var effectiveState = state;
        var effectiveStableId = stableId;
        var lead = TimeSpan.FromSeconds(Math.Max(0, config.PrepareLayoutSwitchLeadSeconds));
        if (lead > TimeSpan.Zero && nextPrepareBell is not null &&
            now >= nextPrepareBell.At - lead && now < nextPrepareBell.At)
        {
            effectiveState = VirtualTimeState.OnClass;
            effectiveStableId = nextPrepareBell.StableId;
        }

        var anchored = MatchAnchor(config, effectiveStableId);
        if (anchored is not null) return anchored;
        return effectiveState switch
        {
            VirtualTimeState.PrepareOnClass or VirtualTimeState.OnClass => "class",
            VirtualTimeState.Breaking or VirtualTimeState.AfterSchool => "break",
            _ => null
        };
    }

    /// <summary>匹配当前生效的时间规则；重叠时按开始时间、名称排序取第一条。</summary>
    public static string? ResolveTimeRule(LayoutConfig config, DateTimeOffset now)
        => (config.TimeRules ?? new List<LayoutTimeRule>())
            .Where(rule => rule.Enabled
                           && rule.DaysOfWeek.Contains(now.DayOfWeek)
                           && now.TimeOfDay >= rule.StartTime.ToTimeSpan()
                           && now.TimeOfDay < rule.EndTime.ToTimeSpan())
            .OrderBy(rule => rule.StartTime)
            .ThenBy(rule => rule.Name, StringComparer.OrdinalIgnoreCase)
            .Select(rule => rule.Target)
            .FirstOrDefault();

    /// <summary>命令目标校验；内置目标不区分大小写，命名目标保留配置中的标准名称。</summary>
    public static LayoutCommandTarget ResolveCommandTarget(string? target, LayoutConfig config)
    {
        var text = (target ?? "").Trim();
        if (text.Length == 0) return LayoutCommandTarget.Invalid("--to 不能为空");
        if (text.Equals("class", StringComparison.OrdinalIgnoreCase)) return new(true, "class", "");
        if (text.Equals("break", StringComparison.OrdinalIgnoreCase)) return new(true, "break", "");

        foreach (var name in config.Targets.Keys)
            if (name.Equals(text, StringComparison.OrdinalIgnoreCase)) return new(true, name, "");
        return LayoutCommandTarget.Invalid("--to 必须是 class、break 或 layout.json Targets 中已定义的命名目标");
    }

}

/// <summary>布局时间规则与倒计时组件共用的晚间食窗口（平日，结束时间不包含）。</summary>
public static class DinnerSchedule
{
    public static readonly TimeOnly Start = new(17, 10, 0);
    public static readonly TimeOnly End = new(17, 45, 0);

    public static bool Contains(DateTime local) =>
        local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) &&
        local.TimeOfDay >= Start.ToTimeSpan() &&
        local.TimeOfDay < End.ToTimeSpan();
}
