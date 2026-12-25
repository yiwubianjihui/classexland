using ClassExland.Contracts;
using ClassExland.Features.Bell;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 2026-12-02：ByBreak 模式的三个例外（午休后第一节 / 间操课间之后不设预备铃）
/// 与 ClassPrepare（无预备铃的课提前 60 秒静默切界面，不响铃、不发通知）。
/// 时间表按平日真实作息构造：07:40 早读、08:00 第一节（连排）、11:57–13:25 午休、
/// 14:15–14:30 间操、15:10–15:25 眼操、17:05–17:45 晚间食（档案里该节 prepMode=Off）。
/// </summary>
public class BellClassPrepareTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 2, 0, 0, 0, TimeSpan.FromHours(8));

    private static BellSlot Class(string id, string start, string end, BellPrepMode? mode = null, int prep = 120,
        int classIndex = 0)
        => new(id, TimeSpan.Parse(start), TimeSpan.Parse(end), BellSlotKind.Class, prep, null, mode,
            $"class:{id}", classIndex);

    private static BellSlot Break(string id, string start, string end, string? name = null)
        => new(id, TimeSpan.Parse(start), TimeSpan.Parse(end), BellSlotKind.Break, 0, null, BreakName: name);

    private static BellTimelineOptions ByBreak => new()
    {
        PrepMode = BellPrepMode.ByBreak,
        BreakPrepRules = BellBreakPrepRule.Defaults
    };

    private static BellSlot[] Weekday() => new[]
    {
        Class("早读", "07:40", "08:00"),
        Class("第一节", "08:00", "08:35"),
        Break("B1", "08:35", "08:50", "课间"),
        Class("第二节", "08:50", "09:25"),
        Break("B2", "09:25", "09:40", "课间"),
        Class("第三节", "09:40", "10:15"),
        Break("午休", "11:57", "13:25", "午休"),
        Class("下午第一节", "13:25", "14:15"),
        Break("间操", "14:15", "14:30", "间操/课间"),
        Class("下午第二节", "14:30", "15:10"),
        Break("眼操", "15:10", "15:25", "眼操/课间"),
        Class("下午第三节", "15:25", "16:05"),
        Break("B7", "16:05", "16:15", "课间"),
        Class("晚间食前", "16:15", "17:05"),
        Break("晚间食", "17:05", "17:45", "晚间食"),
        // 档案里晚间食后第一节的附加设置是 prepMode=Off，这里如实模拟。
        Class("晚间食后", "17:45", "18:25", BellPrepMode.Off)
    };

    private static BellMoment? MomentFor(IReadOnlyList<BellMoment> moments, BellMomentKind kind, string id)
        => moments.FirstOrDefault(m => m.Kind == kind && m.TimeLayoutItemId == id);

    [Fact]
    public void 平日_第一节课不响铃但提前60秒静默切界面()
    {
        var moments = BellTimelineCalculator.Build(Weekday(), ByBreak, Day);

        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "早读"));
        var prepare = MomentFor(moments, BellMomentKind.ClassPrepare, "早读");
        Assert.NotNull(prepare);
        Assert.Equal(TimeSpan.Parse("07:39"), prepare!.At.TimeOfDay);
    }

    [Fact]
    public void 平日_与早读连排的第一节既不响铃也不静默切界面()
    {
        var moments = BellTimelineCalculator.Build(Weekday(), ByBreak, Day);

        // 08:00 前没有课间 → 无预备铃；07:59 落在早读里 → 不生成 ClassPrepare。
        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "第一节"));
        Assert.Null(MomentFor(moments, BellMomentKind.ClassPrepare, "第一节"));
        Assert.NotNull(MomentFor(moments, BellMomentKind.ClassOnNotice, "第一节"));
    }

    [Fact]
    public void 平日_午休后第一节不响铃但提前60秒静默切界面()
    {
        var moments = BellTimelineCalculator.Build(Weekday(), ByBreak, Day);

        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "下午第一节"));
        var prepare = MomentFor(moments, BellMomentKind.ClassPrepare, "下午第一节");
        Assert.NotNull(prepare);
        Assert.Equal(TimeSpan.Parse("13:24"), prepare!.At.TimeOfDay);
    }

    [Fact]
    public void 平日_间操后第一节不响铃()
    {
        var moments = BellTimelineCalculator.Build(Weekday(), ByBreak, Day);

        // 14:15–14:30 间操：15 分钟本应提前 180 秒，但 BreakName 含「间操」是例外。
        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "下午第二节"));
        // 用户 12-02 决定：没有预备铃的课仍提前 60 秒静默切界面。
        var prepare = MomentFor(moments, BellMomentKind.ClassPrepare, "下午第二节");
        Assert.NotNull(prepare);
        Assert.Equal(TimeSpan.Parse("14:29"), prepare!.At.TimeOfDay);
    }

    [Fact]
    public void 间操可通过时间窗静默提前三分钟切界面且仍不响铃()
    {
        var options = new BellTimelineOptions
        {
            PrepMode = BellPrepMode.ByBreak,
            BreakPrepRules = BellBreakPrepRule.Defaults,
            ClassPrepareLeadWindows = new[] { "14:15-14:30=180" }
        };
        var moments = BellTimelineCalculator.Build(Weekday(), options, Day);

        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "下午第二节"));
        Assert.Null(MomentFor(moments, BellMomentKind.PreClassNotice, "下午第二节"));
        var prepare = MomentFor(moments, BellMomentKind.ClassPrepare, "下午第二节");
        Assert.NotNull(prepare);
        Assert.Equal(TimeSpan.Parse("14:27"), prepare!.At.TimeOfDay);
        // 其他无预备铃课仍沿用全局 60 秒。
        Assert.Equal(TimeSpan.Parse("13:24"), MomentFor(moments, BellMomentKind.ClassPrepare, "下午第一节")!.At.TimeOfDay);
    }

    [Fact]
    public void 平日_眼操后仍按十五分钟课间提前三分钟响铃()
    {
        var moments = BellTimelineCalculator.Build(Weekday(), ByBreak, Day);

        // 「眼操/课间」不含「间操」→ 不算例外，15 分钟课间 → 180 秒。
        var bell = MomentFor(moments, BellMomentKind.PrepareBell, "下午第三节");
        Assert.NotNull(bell);
        Assert.Equal(TimeSpan.Parse("15:22"), bell!.At.TimeOfDay);
        Assert.Null(MomentFor(moments, BellMomentKind.ClassPrepare, "下午第三节"));
    }

    [Fact]
    public void 平日_晚间食后第一节不响铃但提前60秒静默切界面()
    {
        var moments = BellTimelineCalculator.Build(Weekday(), ByBreak, Day);

        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "晚间食后"));
        var prepare = MomentFor(moments, BellMomentKind.ClassPrepare, "晚间食后");
        Assert.NotNull(prepare);
        Assert.Equal(TimeSpan.Parse("17:44"), prepare!.At.TimeOfDay);
    }

    [Fact]
    public void 短课间后首节不响铃但提前60秒静默切界面()
    {
        // 21:30–21:35 五分钟课间低于规则阈值 → NoPrep，但 21:34 不在任何上课段里 → 静默切界面。
        var moments = BellTimelineCalculator.Build(new[]
        {
            Class("晚自习前", "20:30", "21:30"),
            Break("短课间", "21:30", "21:35"),
            Class("晚自习", "21:35", "22:15")
        }, ByBreak, Day);

        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "晚自习"));
        var prepare = MomentFor(moments, BellMomentKind.ClassPrepare, "晚自习");
        Assert.NotNull(prepare);
        Assert.Equal(TimeSpan.Parse("21:34"), prepare!.At.TimeOfDay);
    }

    [Fact]
    public void ByBreak_无名称但恰好六十分钟的课间也按午休处理()
    {
        var moments = BellTimelineCalculator.Build(new[]
        {
            Break("长课间", "12:00", "13:00"),
            Class("第五节", "13:00", "13:40")
        }, ByBreak, Day);

        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "第五节"));
        Assert.NotNull(MomentFor(moments, BellMomentKind.ClassPrepare, "第五节"));
    }

    [Fact]
    public void ByBreak_名称含午休即使不足六十分钟也不响铃()
    {
        var moments = BellTimelineCalculator.Build(new[]
        {
            Break("午间", "12:10", "12:50", "午休"),
            Class("第五节", "12:50", "13:30")
        }, ByBreak, Day);

        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "第五节"));
    }

    [Fact]
    public void Fixed_显式提前量不受午休例外影响()
    {
        // Fixed 是显式单节设置，只在 ByBreak 模式应用例外。
        var moments = BellTimelineCalculator.Build(new[]
        {
            Break("午休", "11:57", "13:25", "午休"),
            Class("下午第一节", "13:25", "14:15", BellPrepMode.Fixed)
        }, new BellTimelineOptions
        {
            PrepMode = BellPrepMode.Fixed,
            BreakPrepRules = BellBreakPrepRule.Defaults
        }, Day);

        var bell = MomentFor(moments, BellMomentKind.PrepareBell, "下午第一节");
        Assert.NotNull(bell);
        Assert.Equal(TimeSpan.Parse("13:23"), bell!.At.TimeOfDay);
        Assert.Null(MomentFor(moments, BellMomentKind.ClassPrepare, "下午第一节"));
    }

    [Fact]
    public void 连堂第二段不生成ClassPrepare()
    {
        var slots = new[]
        {
            Break("B0", "09:30", "09:40"),
            Class("C1", "09:40", "10:15", classIndex: 1),
            Class("C2", "10:15", "10:50", classIndex: 2)
        };
        var options = new BellTimelineOptions
        {
            PrepMode = BellPrepMode.ByBreak,
            BreakPrepRules = BellBreakPrepRule.Defaults,
            ConsecutiveResolver = index => index == 1
        };

        var moments = BellTimelineCalculator.Build(slots, options, Day);

        // 连堂第二段是连续上课段，本来就不该有任何"课前"事件。
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassPrepare && m.TimeLayoutItemId == "C2");
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PrepareBell && m.TimeLayoutItemId == "C2");
    }

    [Fact]
    public void 长课间_三十五分钟晚间食不设预备铃()
    {
        var moments = BellTimelineCalculator.Build(new[]
        {
            Class("晚间食前", "16:25", "17:10"),
            Break("晚间食", "17:10", "17:45", "晚间食"),
            Class("晚间食后", "17:45", "19:40")
        }, ByBreak, Day);

        Assert.Null(MomentFor(moments, BellMomentKind.PrepareBell, "晚间食后"));
        var prepare = MomentFor(moments, BellMomentKind.ClassPrepare, "晚间食后");
        Assert.NotNull(prepare);
        Assert.Equal(TimeSpan.Parse("17:44"), prepare!.At.TimeOfDay);
    }

    [Fact]
    public void 长课间_二十分钟仍按十五分钟规则()
    {
        var moments = BellTimelineCalculator.Build(new[]
        {
            Class("前一节", "08:40", "09:00"),
            Break("二十分钟课间", "09:00", "09:20"),
            Class("后一节", "09:20", "10:00")
        }, ByBreak, Day);

        var prepare = MomentFor(moments, BellMomentKind.PrepareBell, "后一节");
        Assert.NotNull(prepare);
        Assert.Equal(TimeSpan.Parse("09:17"), prepare!.At.TimeOfDay);
    }
}
