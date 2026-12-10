using ClassExland.Contracts;
using ClassExland.Features.Bell;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 预备铃时间轴的纯逻辑测试。
/// 规则基准：预备铃前 60 秒预告 → 预备铃进入上课 → 正式铃仅提醒 → 下课后默认延迟 120 秒才下课。
/// </summary>
public class BellTimelineCalculatorTests
{
    private static readonly DateTimeOffset Day = new(2026, 3, 2, 0, 0, 0, TimeSpan.FromHours(8));

    private static BellSlot Class(string id, string start, string end, int prep = 120, string? subject = null)
        => new(id, TimeSpan.Parse(start), TimeSpan.Parse(end), BellSlotKind.Class, prep, subject);

    private static BellSlot Break(string id, string start, string end)
        => new(id, TimeSpan.Parse(start), TimeSpan.Parse(end), BellSlotKind.Break, 0, null);

    private static BellTimelineOptions Default => new();

    private static BellMoment Single(IReadOnlyList<BellMoment> moments, BellMomentKind kind)
        => Assert.Single(moments.Where(m => m.Kind == kind));

    private static TimeSpan TimeOf(DateTimeOffset at) => at.TimeOfDay;

    [Fact]
    public void Build_空课表返回空()
    {
        Assert.Empty(BellTimelineCalculator.Build(Array.Empty<BellSlot>(), Default, Day));
    }

    [Fact]
    public void Build_单节课前面没有课间时只推上课与下课_不响预备铃()
    {
        // 新规则：预备铃只在该节前面确实是"课间"时才响。
        // 单节课孤立存在（前面没下课）时不该凭空响铃。
        var moments = BellTimelineCalculator.Build(new[] { Class("A", "08:00", "08:40") }, Default, Day);

        Assert.Equal(2, moments.Count);
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PrepareBell);
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PreClassNotice);
        Assert.Equal(TimeSpan.Parse("08:00"), TimeOf(Single(moments, BellMomentKind.ClassOnNotice).At));
        Assert.Equal(TimeSpan.Parse("08:42"), TimeOf(Single(moments, BellMomentKind.ClassEnd).At));
    }

    [Fact]
    public void Build_课间之后那节课生成四个时刻且时间正确()
    {
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B0", "07:30", "08:00"), Class("A", "08:00", "08:40") }, Default, Day);

        Assert.Equal(4, moments.Count);
        Assert.Equal(TimeSpan.Parse("07:57"), TimeOf(Single(moments, BellMomentKind.PreClassNotice).At));
        Assert.Equal(TimeSpan.Parse("07:58"), TimeOf(Single(moments, BellMomentKind.PrepareBell).At));
        Assert.Equal(TimeSpan.Parse("08:00"), TimeOf(Single(moments, BellMomentKind.ClassOnNotice).At));
        Assert.Equal(TimeSpan.Parse("08:42"), TimeOf(Single(moments, BellMomentKind.ClassEnd).At));
    }

    [Fact]
    public void Build_十分钟课间默认跳过预告但保留预备铃()
    {
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B", "09:25", "09:35"), Class("A", "09:35", "10:10") }, Default, Day);

        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PreClassNotice);
        Assert.Equal(TimeSpan.Parse("09:33"), TimeOf(Single(moments, BellMomentKind.PrepareBell).At));
    }

    [Fact]
    public void Build_打开选项后十分钟课间恢复预告()
    {
        var options = Default with { EnablePreNoticeFor10MinuteBreaks = true };
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B", "09:25", "09:35"), Class("A", "09:35", "10:10") }, options, Day);

        Assert.Equal(TimeSpan.Parse("09:32"), TimeOf(Single(moments, BellMomentKind.PreClassNotice).At));
        Assert.Equal(TimeSpan.Parse("09:33"), TimeOf(Single(moments, BellMomentKind.PrepareBell).At));
    }

    [Fact]
    public void Build_连续两节课之间不插预备铃()
    {
        // 07:00–07:05 与 07:05–07:25 是连排上课段，中间没有下课，
        // 第二段前面不该出现预备铃（否则会在上课中间突然响）。
        var moments = BellTimelineCalculator.Build(
            new[] { Class("A", "07:00", "07:05"), Class("B", "07:05", "07:25") }, Default, Day);

        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PrepareBell);
        Assert.Equal(2, moments.Count(m => m.Kind == BellMomentKind.ClassOnNotice));
    }

    [Fact]
    public void Build_连续第二段无预备铃时正式上课压制上节延迟下课()
    {
        var moments = BellTimelineCalculator.Build(new[]
        {
            Class("A", "07:00", "07:05"),
            Class("B", "07:05", "07:25", prep: BellSettings.NoPrep)
        }, Default, Day);

        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "A");
        Assert.Contains(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "B");
        Assert.Contains(moments, m => m.Kind == BellMomentKind.ClassOnNotice && m.TimeLayoutItemId == "B");
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PrepareBell);
    }

    [Fact]
    public void Build_零时长课间不算真正课间且不产生预备铃()
    {
        var moments = BellTimelineCalculator.Build(new[]
        {
            Class("A", "07:00", "07:05"),
            Break("ZERO", "07:05", "07:05"),
            Class("B", "07:05", "07:25")
        }, Default, Day);

        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PrepareBell);
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PreClassNotice);
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "A");
    }

    [Fact]
    public void Build_下课后真实课间才允许下一节预备铃()
    {
        var moments = BellTimelineCalculator.Build(new[]
        {
            Class("A", "07:00", "07:05"),
            Break("REAL", "07:05", "07:15"),
            Class("B", "07:15", "07:25")
        }, Default, Day);

        Assert.Contains(moments, m => m.Kind == BellMomentKind.PrepareBell && m.TimeLayoutItemId == "B");
        Assert.Contains(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "A");
    }

    [Fact]
    public void Build_下课事件严格延迟到物理下课60秒后()
    {
        var options = Default with { ClassEndDelaySeconds = 60 };
        var moments = BellTimelineCalculator.Build(new[] { Class("A", "08:00", "08:40") }, options, Day);

        Assert.Equal(TimeSpan.Parse("08:41"), TimeOf(Single(moments, BellMomentKind.ClassEnd).At));
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassEnd && m.At == Day.AddHours(8).AddMinutes(40));
    }

    [Fact]
    public void Build_按时间升序排列()
    {
        var moments = BellTimelineCalculator.Build(
            new[] { Class("A", "08:00", "08:40"), Class("B", "08:50", "09:30") }, Default, Day);

        var sorted = moments.OrderBy(m => m.At).Select(m => m.At).ToList();
        Assert.Equal(sorted, moments.Select(m => m.At).ToList());
    }

    [Fact]
    public void Build_课间槽位不产生事件()
    {
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B0", "07:30", "08:00"), Class("A", "08:00", "08:40") }, Default, Day);

        Assert.Equal(4, moments.Count);
    }

    [Fact]
    public void Build_提前量为负表示这一节关闭_不响预备铃()
    {
        // 约定：PrepSeconds == BellSettings.NoPrep(-1) 表示显式关闭，
        // 只保留正式上课与下课事件，不响预备铃、也不发预告。
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B0", "07:50", "08:00"), Class("A", "08:00", "08:40", prep: BellSettings.NoPrep) }, Default, Day);

        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PrepareBell);
        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PreClassNotice);
        Assert.Equal(TimeSpan.Parse("08:00"), TimeOf(Single(moments, BellMomentKind.ClassOnNotice).At));
    }

    [Fact]
    public void Build_预告越过课间起点时裁剪到课间中点()
    {
        // 预备 10 分钟 + 预告 1 分钟 = 11 分钟前 → 07:49，早于课间起点 07:50
        var options = Default with { EnablePreNoticeFor10MinuteBreaks = true };
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B0", "07:50", "08:00"), Class("A", "08:00", "08:40", prep: 600) },
            options, Day);

        Assert.Equal(TimeSpan.Parse("07:55"), TimeOf(Single(moments, BellMomentKind.PreClassNotice).At));
    }

    [Fact]
    public void Build_预告越过课间且策略为跳过时不产生预告()
    {
        var options = Default with
        {
            EnablePreNoticeFor10MinuteBreaks = true,
            PreNoticeOverflow = PreNoticeOverflowPolicy.Skip
        };
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B0", "07:50", "08:00"), Class("A", "08:00", "08:40", prep: 600) },
            options, Day);

        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.PreClassNotice);
        Assert.Equal(3, moments.Count);
    }

    [Fact]
    public void Build_预告在课间之内时保持原时间不裁剪()
    {
        // 课间 07:30–08:00，预备 600 秒 + 预告 60 秒 → 07:49，仍落在课间内，应保持原值。
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B0", "07:30", "08:00"), Class("A", "08:00", "08:40", prep: 600) }, Default, Day);

        Assert.Equal(TimeSpan.Parse("07:49"), TimeOf(Single(moments, BellMomentKind.PreClassNotice).At));
    }

    [Fact]
    public void Build_下一节预备铃早于上节下课延迟时丢弃上节下课事件()
    {
        // A 08:00–08:40，下课延迟到 08:42；B 08:45 上课但预备 5 分钟 → 预备铃 08:40，抢先于 A 的下课
        var moments = BellTimelineCalculator.Build(new[]
        {
            Class("A", "08:00", "08:40"),
            Break("B0", "08:40", "08:45"),
            Class("B", "08:45", "09:25", prep: 300)
        }, Default, Day);

        Assert.DoesNotContain(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "A");
        Assert.Contains(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "B");
        Assert.Contains(moments, m => m.Kind == BellMomentKind.PrepareBell && m.TimeLayoutItemId == "B");
    }

    [Fact]
    public void Build_预备铃不抢先时保留下课事件()
    {
        var moments = BellTimelineCalculator.Build(new[]
        {
            Class("A", "08:00", "08:40"),
            Break("B0", "08:40", "08:50"),
            Class("B", "08:50", "09:30") // 预备铃 08:48，晚于 A 的下课 08:42
        }, Default, Day);

        Assert.Contains(moments, m => m.Kind == BellMomentKind.ClassEnd && m.TimeLayoutItemId == "A");
    }

    [Fact]
    public void Build_事件携带槽位稳定Id()
    {
        const string stableId = "class:11111111-1111-1111-1111-111111111111|slot:0";
        var slot = Class("A", "08:00", "08:40") with { StableId = stableId };
        var moments = BellTimelineCalculator.Build(
            new[] { Break("B0", "07:50", "08:00"), slot }, Default, Day);

        Assert.All(moments, m => Assert.Equal(stableId, m.StableId));
    }

    [Fact]
    public void FindMakeup_取窗口内最近一条已过去的事件()
    {
        var moments = BellTimelineCalculator.Build(new[] { Class("A", "08:00", "08:40") }, Default, Day);
        var now = Day.AddHours(8).AddSeconds(5); // 08:00:05，刚过正式铃

        var makeup = BellTimelineCalculator.FindMakeup(moments, now, TimeSpan.FromMinutes(30));
        Assert.NotNull(makeup);
        Assert.Equal(BellMomentKind.ClassOnNotice, makeup!.Kind);
    }

    [Fact]
    public void FindMakeup_窗口外不补发()
    {
        var moments = BellTimelineCalculator.Build(new[] { Class("A", "08:00", "08:40") }, Default, Day);
        var now = Day.AddHours(8).AddMinutes(20);

        Assert.Null(BellTimelineCalculator.FindMakeup(moments, now, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void NextAfter_严格晚于当前时刻()
    {
        var moments = BellTimelineCalculator.Build(new[] { Class("A", "08:00", "08:40") }, Default, Day);

        var next = BellTimelineCalculator.NextAfter(moments, Day.AddHours(8)); // 恰好 08:00
        Assert.NotNull(next);
        Assert.Equal(BellMomentKind.ClassEnd, next!.Kind);
    }

    [Fact]
    public void NextAfter_全部过去时返回null()
    {
        var moments = BellTimelineCalculator.Build(new[] { Class("A", "08:00", "08:40") }, Default, Day);
        Assert.Null(BellTimelineCalculator.NextAfter(moments, Day.AddHours(12)));
    }

    // ---- 1.0.0.45：最后一节课判定（IsLastClass）与「只含课间」的作息 ----

    /// <summary>宿主槽位键的真实形状：{档案ID}|{开始}|{结束}，末段是结束时刻。</summary>
    private static string Key(string start, string end) => $"layout-1|{start}|{end}";

    [Fact]
    public void 最后一节课_取开始时刻最晚的上课段()
    {
        var slots = new[]
        {
            Class(Key("08:00:00", "08:45:00"), "08:00", "08:45"),
            Break(Key("08:45:00", "09:00:00"), "08:45", "09:00"),
            Class(Key("15:00:00", "15:45:00"), "15:00", "15:45"),
            Class(Key("09:00:00", "09:45:00"), "09:00", "09:45")   // 手工录入的乱序作息
        };

        Assert.Equal(Key("15:00:00", "15:45:00"), BellTimelineCalculator.LastClassSlotId(slots));
    }

    [Fact]
    public void 最后一节课_整键相等才算_中间课节不误判为放学()
    {
        var last = Key("15:00:00", "15:45:00");
        Assert.True(BellTimelineCalculator.IsLastClassSlot(last, last));
        Assert.False(BellTimelineCalculator.IsLastClassSlot(last, Key("09:00:00", "15:45:00")));
        Assert.False(BellTimelineCalculator.IsLastClassSlot(last, Key("15:00:00", "15:45:00 ")));
        Assert.False(BellTimelineCalculator.IsLastClassSlot("", last));
        Assert.False(BellTimelineCalculator.IsLastClassSlot(last, null));
    }

    [Fact]
    public void 旧实现的开始时刻后缀匹配永远为假()
    {
        // 记录这条是为了说明 bug：键的末段是结束时刻，用 "|{开始}" 做 EndsWith 永远不命中，
        // 于是放学后状态一直停在课间（CountdownComponent 也就看不到「已放学」）。
        var lastKey = Key("15:00:00", "15:45:00");
        Assert.False(lastKey.EndsWith("|15:00:00", StringComparison.Ordinal));
        Assert.True(BellTimelineCalculator.IsLastClassSlot(lastKey, lastKey));
    }

    [Fact]
    public void 只含课间的作息_没有最后一节课且不抛异常()
    {
        var slots = new[] { Break(Key("08:00:00", "08:40:00"), "08:00", "08:40") };
        Assert.Equal("", BellTimelineCalculator.LastClassSlotId(slots));
        Assert.False(BellTimelineCalculator.IsLastClassSlot(BellTimelineCalculator.LastClassSlotId(slots),
            Key("08:00:00", "08:40:00")));

        // Max() 在没有上课段时会抛 InvalidOperationException，1.0.0.45 起返回空时间轴而不是炸掉整个 tick。
        var moments = BellTimelineCalculator.Build(slots, Default, Day);
        Assert.Empty(moments);
    }
}
