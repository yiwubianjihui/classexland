using ClassExland.Contracts;
using ClassExland.Features.Layout;
using Xunit;

namespace ClassExland.Tests;

public class CountdownCalculatorTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 28, 0, 0, 0, TimeSpan.FromHours(8));

    private static TimelineSegment Segment(
        string id,
        VirtualTimeState kind,
        string start,
        string end)
        => new(kind, id, Day.Add(TimeSpan.Parse(start)), Day.Add(TimeSpan.Parse(end)), null);

    private static readonly IReadOnlyList<TimelineSegment> Segments = new[]
    {
        Segment("break-before", VirtualTimeState.Breaking, "07:50", "08:00"),
        Segment("class-a", VirtualTimeState.OnClass, "08:00", "08:40"),
        Segment("break-after", VirtualTimeState.Breaking, "08:40", "08:50"),
        Segment("class-b", VirtualTimeState.OnClass, "08:50", "09:30")
    };

    [Fact]
    public void Resolve_上课时倒计时到真实课节结束()
    {
        var view = CountdownCalculator.Resolve(Segments, Day.AddHours(8).AddMinutes(10), VirtualTimeState.OnClass);

        Assert.NotNull(view);
        Assert.Equal("class-a", view!.StableId);
        Assert.Equal(TimeSpan.FromMinutes(30), view.Remaining);
        Assert.Equal("本课节", view.Label);
    }

    [Fact]
    public void Resolve_课间倒计时到真实课间结束()
    {
        var view = CountdownCalculator.Resolve(Segments, Day.AddHours(8).AddMinutes(45), VirtualTimeState.Breaking);

        Assert.NotNull(view);
        Assert.Equal("break-after", view!.StableId);
        Assert.Equal(TimeSpan.FromMinutes(5), view.Remaining);
        Assert.Equal("课间", view.Label);
    }

    [Fact]
    public void Resolve_预备状态倒计时到下一节课开始()
    {
        var view = CountdownCalculator.Resolve(Segments, Day.AddHours(7).AddMinutes(55), VirtualTimeState.PrepareOnClass);

        Assert.NotNull(view);
        Assert.Equal("class-a", view!.StableId);
        Assert.Equal(TimeSpan.FromMinutes(5), view.Remaining);
    }

    [Fact]
    public void Resolve_预备状态已进入课节时倒计时到课节结束()
    {
        var view = CountdownCalculator.Resolve(Segments, Day.AddHours(8).AddMinutes(5), VirtualTimeState.PrepareOnClass);

        Assert.NotNull(view);
        Assert.Equal("class-a", view!.StableId);
        Assert.Equal(TimeSpan.FromMinutes(35), view.Remaining);
        Assert.Equal(Day.AddHours(8).AddMinutes(40), view.End);
    }

    [Fact]
    public void Resolve_下课延迟期间保持零而不延长课节()
    {
        var view = CountdownCalculator.Resolve(Segments, Day.AddHours(8).AddMinutes(40).AddSeconds(30), VirtualTimeState.OnClass);

        Assert.NotNull(view);
        Assert.Equal("class-a", view!.StableId);
        Assert.Equal(TimeSpan.Zero, view.Remaining);
    }

    [Fact]
    public void Resolve_放学后不显示虚假倒计时()
    {
        Assert.Null(CountdownCalculator.Resolve(Segments, Day.AddHours(17), VirtualTimeState.AfterSchool));
    }

    [Fact]
    public void Resolve_边界时刻进入下一时段()
    {
        var view = CountdownCalculator.Resolve(Segments, Day.AddHours(8), VirtualTimeState.None);

        Assert.NotNull(view);
        Assert.Equal("class-a", view!.StableId);
        Assert.Equal(TimeSpan.FromMinutes(40), view.Remaining);
    }

    [Fact]
    public void Resolve_空课表返回空()
    {
        Assert.Null(CountdownCalculator.Resolve(Array.Empty<TimelineSegment>(), Day, VirtualTimeState.None));
    }

    [Fact]
    public void Resolve_精确结束边界进入下一时段()
    {
        var view = CountdownCalculator.Resolve(Segments, Day.AddHours(8).AddMinutes(40), VirtualTimeState.None);

        Assert.NotNull(view);
        Assert.Equal("break-after", view!.StableId);
        Assert.Equal(TimeSpan.FromMinutes(10), view.Remaining);
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(59, "00:59")]
    [InlineData(60, "01:00")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    public void Format_按秒向上取整并选择时长格式(int seconds, string expected)
    {
        Assert.Equal(expected, CountdownCalculator.Format(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Format_小数秒向上取整()
    {
        Assert.Equal("00:01", CountdownCalculator.Format(TimeSpan.FromMilliseconds(1)));
        Assert.Equal("00:02", CountdownCalculator.Format(TimeSpan.FromMilliseconds(1001)));
    }
}
