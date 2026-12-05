using ClassExland.Contracts;
using ClassExland.Features.Layout;
using ClassExland.Features.Layout.Controls;
using Xunit;

namespace ClassExland.Tests;

public class CountdownComponentPolicyTests
{
    private static readonly DateTime Monday = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Local);
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);
    private static readonly DateTimeOffset DinnerStart = new(Monday.Year, Monday.Month, Monday.Day, 17, 10, 0, ChinaOffset);
    private static readonly DateTimeOffset DinnerEnd = new(Monday.Year, Monday.Month, Monday.Day, 17, 45, 0, ChinaOffset);
    private static readonly TimelineSegment Dinner = new(
        VirtualTimeState.Breaking,
        "break:b44c5ca5-3232-4559-ba64-6adfda4dcd5e|slot:20",
        DinnerStart,
        DinnerEnd,
        null);

    [Fact]
    public void 晚间食边界_仍与布局切换共用17点10分到17点45分()
    {
        Assert.Equal(new TimeOnly(17, 10), DinnerSchedule.Start);
        Assert.Equal(new TimeOnly(17, 45), DinnerSchedule.End);
    }

    [Theory]
    [InlineData(8, 0, 0)]
    [InlineData(11, 30, 0)]
    [InlineData(17, 9, 59)]
    [InlineData(17, 10, 0)]
    [InlineData(17, 45, 0)]
    [InlineData(22, 30, 0)]
    public void ShouldShow_全时段普适可见(int hour, int minute, int second)
    {
        var local = new DateTime(Monday.Year, Monday.Month, Monday.Day, hour, minute, second, DateTimeKind.Local);

        Assert.True(CountdownComponentPolicy.ShouldShow(local, isManagementMode: false));
    }

    [Theory]
    [InlineData(28)]
    [InlineData(29)]
    public void ShouldShow_周末也普适(int day)
    {
        var local = new DateTime(2026, 11, day, 17, 30, 0, DateTimeKind.Local);

        Assert.True(CountdownComponentPolicy.ShouldShow(local, isManagementMode: false));
    }

    [Theory]
    [InlineData(28, 8, 0)]
    [InlineData(29, 17, 30)]
    [InlineData(30, 8, 0)]
    [InlineData(30, 18, 0)]
    public void ShouldShow_编辑模式强制可见(int day, int hour, int minute)
    {
        var local = new DateTime(2026, 11, day, hour, minute, 0, DateTimeKind.Local);

        Assert.True(CountdownComponentPolicy.ShouldShow(local, isManagementMode: true));
    }

    [Fact]
    public void Resolve_使用CurrentSegment物理边界而不受延迟状态影响()
    {
        var view = CountdownComponentPolicy.Resolve(Dinner, DinnerStart.AddMinutes(25));

        Assert.NotNull(view);
        Assert.Equal(Dinner.StableId, view!.StableId);
        Assert.Equal(VirtualTimeState.Breaking, view.Kind);
        Assert.Equal(TimeSpan.FromMinutes(10), view.Remaining);
        Assert.Equal(DinnerEnd, view.End);
        Assert.Equal("课间", view.Label);
    }

    [Fact]
    public void Resolve_上午课节同样按物理边界倒计时()
    {
        var start = new DateTimeOffset(2026, 11, 30, 8, 0, 0, ChinaOffset);
        var segment = new TimelineSegment(VirtualTimeState.OnClass, "class:morning", start,
            start.AddMinutes(40), null);

        var view = CountdownComponentPolicy.Resolve(segment, start.AddMinutes(10));

        Assert.NotNull(view);
        Assert.Equal(TimeSpan.FromMinutes(30), view!.Remaining);
        Assert.Equal("本课节", view.Label);
    }

    [Fact]
    public void Resolve_开始边界显示完整35分钟()
    {
        var view = CountdownComponentPolicy.Resolve(Dinner, DinnerStart);

        Assert.NotNull(view);
        Assert.Equal(TimeSpan.FromMinutes(35), view!.Remaining);
    }

    [Fact]
    public void Resolve_结束前最后小数秒向上取整为1秒()
    {
        var view = CountdownComponentPolicy.Resolve(Dinner, DinnerEnd.AddMilliseconds(-1));

        Assert.NotNull(view);
        Assert.Equal(TimeSpan.FromSeconds(1), view!.Remaining);
    }

    [Fact]
    public void Resolve_到达物理结束边界不显示00秒()
    {
        Assert.Null(CountdownComponentPolicy.Resolve(Dinner, DinnerEnd));
    }

    [Fact]
    public void Resolve_不接受已经结束的旧CurrentSegment()
    {
        var previousClass = new TimelineSegment(
            VirtualTimeState.OnClass,
            "class:previous",
            DinnerStart.AddHours(-1),
            DinnerStart,
            null);

        Assert.Null(CountdownComponentPolicy.Resolve(previousClass, DinnerStart));
        Assert.Null(CountdownComponentPolicy.Resolve(null, DinnerStart));
    }
}
