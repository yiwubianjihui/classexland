using ClassExland.Contracts;
using ClassExland.Features.Bell;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 普适化选项：无预备铃名称、时间窗、午休阈值、规则容差、静默切界面开关都可由
/// bell-options.json 覆盖，不再写死某一所学校的规则。
/// </summary>
public class BellPolicyConfigTests
{
    private static readonly IReadOnlyList<BellBreakPrepRule> Rules = BellBreakPrepRule.Defaults;

    private static int Resolve(
        TimeSpan length, string name = "", TimeSpan? start = null, TimeSpan? end = null,
        IReadOnlyList<string>? names = null, IReadOnlyList<string>? windows = null,
        int lunch = 60, int tolerance = 5)
        => BellPrepPolicy.Resolve(
            120, BellPrepMode.ByBreak, BellPrepMode.ByBreak,
            afterBreak: true, breakLength: length, breakName: name, rules: Rules,
            breakStart: start, breakEnd: end,
            noPrepNames: names, noPrepWindows: windows,
            lunchBreakMinutes: lunch, longBreakToleranceMinutes: tolerance);

    [Fact]
    public void 自定义无预备铃名称()
    {
        Assert.Equal(BellSettings.NoPrep, Resolve(TimeSpan.FromMinutes(15), "大课间",
            names: new[] { "大课间" }));
        // 默认名称不含「大课间」时仍按 15 分钟规则响
        Assert.Equal(180, Resolve(TimeSpan.FromMinutes(15), "大课间"));
    }

    [Fact]
    public void 自定义无预备铃时间窗()
    {
        var windows = new[] { "14:15-14:30" };
        Assert.Equal(BellSettings.NoPrep, Resolve(
            TimeSpan.FromMinutes(15), "", TimeSpan.Parse("14:15"), TimeSpan.Parse("14:30"),
            windows: windows));
        Assert.Equal(180, Resolve(
            TimeSpan.FromMinutes(15), "", TimeSpan.Parse("15:10"), TimeSpan.Parse("15:25"),
            windows: windows));
    }

    [Fact]
    public void 自定义规则容差()
    {
        // 30 分钟课间：默认容差 5（15+5=20）不响；容差 20（15+20=35）按 15 分钟规则响。
        Assert.Equal(BellSettings.NoPrep, Resolve(TimeSpan.FromMinutes(30)));
        Assert.Equal(180, Resolve(TimeSpan.FromMinutes(30), tolerance: 20));
    }

    [Fact]
    public void 自定义午休阈值()
    {
        // 40 分钟课间：默认 60 分钟午休阈值下属于长课间不响；
        // 把午休阈值降到 40 仍然不响（午休规则），降到 30 也是不响。
        Assert.Equal(BellSettings.NoPrep, Resolve(TimeSpan.FromMinutes(40), lunch: 40));
        // 20 分钟课间：午休 20 → 不响；午休 60 → 仍在 15+5 容差内 → 180
        Assert.Equal(BellSettings.NoPrep, Resolve(TimeSpan.FromMinutes(20), lunch: 20));
        Assert.Equal(180, Resolve(TimeSpan.FromMinutes(20), lunch: 60));
    }

    [Fact]
    public void 关闭静默切界面后不再生成ClassPrepare()
    {
        var slots = new[]
        {
            new BellSlot("first", TimeSpan.Parse("07:40"), TimeSpan.Parse("08:00"),
                BellSlotKind.Class, 120, null, null, "class:first", 1)
        };
        var options = new BellTimelineOptions
        {
            PrepMode = BellPrepMode.ByBreak,
            BreakPrepRules = Rules,
            EnableClassPrepare = false
        };
        var moments = BellTimelineCalculator.Build(slots, options,
            new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.FromHours(8)));
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassPrepare);
    }

    [Fact]
    public void 自定义静默提前秒数()
    {
        var slots = new[]
        {
            new BellSlot("first", TimeSpan.Parse("07:40"), TimeSpan.Parse("08:00"),
                BellSlotKind.Class, 120, null, null, "class:first", 1)
        };
        var options = new BellTimelineOptions
        {
            PrepMode = BellPrepMode.ByBreak,
            BreakPrepRules = Rules,
            EnableClassPrepare = true,
            ClassPrepareLeadSeconds = 90
        };
        var moments = BellTimelineCalculator.Build(slots, options,
            new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.FromHours(8)));
        var prepare = Assert.Single(moments.Where(m => m.Kind == BellMomentKind.ClassPrepare));
        Assert.Equal(TimeSpan.Parse("07:38:30"), prepare.At.TimeOfDay);
    }
}
