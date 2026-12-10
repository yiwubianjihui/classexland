using ClassIsland.Shared.Models.Profile;

namespace ClassExland.Features.Bell;

/// <summary>课表里的一节上课段（TimeType=0），供设置页与 CLI 共用同一套序号。</summary>
public sealed record BellSlotInfo(
    int Index,
    Guid LayoutId,
    string LayoutName,
    int IndexInLayout,
    string SlotKey,
    string Display,
    TimeSpan Start,
    TimeSpan End,
    int EffectivePrep,
    bool Overridden);

/// <summary>
/// 把档案时间表展平成稳定的上课段列表。排序规则固定为「时间表名 → 开始时间」，
/// 保证设置页表格与 <c>cex bell list --index</c> 的序号永远对得上。
/// </summary>
public static class BellSlotCatalog
{
    public static IReadOnlyList<BellSlotInfo> Enumerate(Profile? profile, BellSettings settings)
    {
        var result = new List<BellSlotInfo>();
        if (profile?.TimeLayouts == null) return result;

        var layouts = profile.TimeLayouts
            .OrderBy(p => p.Value?.Name ?? "", StringComparer.Ordinal)
            .ThenBy(p => p.Key);

        var index = 0;
        foreach (var (layoutId, layout) in layouts)
        {
            if (layout?.Layouts == null) continue;

            var items = layout.Layouts.OrderBy(item => item.StartTime).ToList();
            var inLayout = 0;
            foreach (var item in items.Where(item => item.TimeType == 0))
            {
                index++;
                inLayout++;
                var key = BellProfileWriter.MakeSlotKey(layoutId, item);
                var attached = item.GetAttachedObject<BellSlotSettings>(BellConstants.SlotAttachedGuid);
                // 宿主在附加设置上提供了启用开关，关掉等同于「本节不设预备铃」。
                var active = attached is { IsAttachSettingsEnabled: true };
                var overridden = active || settings.HasPrepOverride(key);

                // 与运行时 BellTimelineCalculator 相同的「前一课间 / 前一节课」语义。
                var previousBreak = items
                    .Where(b => b.TimeType == 1 && b.EndTime <= item.StartTime)
                    .OrderByDescending(b => b.EndTime)
                    .FirstOrDefault();
                var previousClass = items
                    .Where(c => c.TimeType == 0 && c.EndTime <= item.StartTime && !ReferenceEquals(c, item))
                    .OrderByDescending(c => c.EndTime)
                    .FirstOrDefault();
                var afterBreak = previousBreak != null
                                 && previousBreak.EndTime > previousBreak.StartTime
                                 && (previousClass == null || previousBreak.StartTime >= previousClass.EndTime);
                TimeSpan? breakLength = previousBreak is null
                    ? null
                    : previousBreak.EndTime - previousBreak.StartTime;

                var slotMode = attached?.PrepMode
                               ?? settings.Slots.FirstOrDefault(s => s.Id == key)?.PrepMode;
                var slotPrep = attached is not null ? attached.PrepSeconds : settings.GetPrep(key);
                var effective = attached is { IsAttachSettingsEnabled: false }
                    ? BellSettings.NoPrep
                    : BellPrepPolicy.Resolve(
                        slotPrep, slotMode, settings.DefaultPrepMode,
                        afterBreak, breakLength, previousBreak?.BreakName, settings.BreakPrepRules,
                        previousBreak?.StartTime, previousBreak?.EndTime,
                        settings.NoPrepBreakNames, settings.NoPrepBreakWindows,
                        settings.LunchBreakMinutes, settings.LongBreakToleranceMinutes);

                var name = string.IsNullOrWhiteSpace(layout.Name) ? "时间表" : layout.Name;
                var time = $"{item.StartTime:hh\\:mm}-{item.EndTime:hh\\:mm}";

                result.Add(new BellSlotInfo(
                    index,
                    layoutId,
                    name,
                    inLayout,
                    key,
                    $"{name} · 第 {inLayout} 节 {time}",
                    item.StartTime,
                    item.EndTime,
                    effective,
                    overridden));
            }
        }

        return result;
    }
}
