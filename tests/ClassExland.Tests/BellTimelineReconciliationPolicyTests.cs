using ClassExland.Contracts;
using ClassExland.Features.Bell;
using Xunit;

namespace ClassExland.Tests;

public class BellTimelineReconciliationPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void 启动与显式重载请求始终对账()
    {
        Assert.True(BellTimelineReconciliationPolicy.ShouldReconcile(
            false, false, VirtualTimeState.None, false, Now, Now, Now));
        Assert.True(BellTimelineReconciliationPolicy.ShouldReconcile(
            true, true, VirtualTimeState.OnClass, true, Now, Now, Now));
    }

    [Fact]
    public void 无时间轴的None状态每秒低频重试且合法课前None不覆盖预告()
    {
        Assert.False(BellTimelineReconciliationPolicy.ShouldReconcile(
            true, false, VirtualTimeState.None, false, Now, Now.AddMilliseconds(-999), Now));
        Assert.True(BellTimelineReconciliationPolicy.ShouldReconcile(
            true, false, VirtualTimeState.None, false, Now, Now.AddSeconds(-1), Now));
        Assert.True(BellTimelineReconciliationPolicy.ShouldReconcile(
            true, false, VirtualTimeState.None, false, Now, default, Now));
        Assert.False(BellTimelineReconciliationPolicy.ShouldReconcile(
            true, false, VirtualTimeState.None, true, Now, Now.AddSeconds(-10), Now));
    }

    [Fact]
    public void 已推导出上课状态时普通tick不重复对账()
    {
        Assert.False(BellTimelineReconciliationPolicy.ShouldReconcile(
            true, false, VirtualTimeState.OnClass, true, Now, Now.AddMinutes(-10), Now));
    }

    [Fact]
    public void 同日休眠恢复的tick间隔达到五秒时强制对账()
    {
        Assert.False(BellTimelineReconciliationPolicy.ShouldReconcile(
            true, false, VirtualTimeState.OnClass, true, Now, Now, Now.AddSeconds(-4)));
        Assert.True(BellTimelineReconciliationPolicy.ShouldReconcile(
            true, false, VirtualTimeState.OnClass, true, Now, Now, Now.AddSeconds(-5)));
    }

    [Fact]
    public void 到期超过五秒才算陈旧()
    {
        // 4.9 秒内仍算实时（补铃声/通知）；恰好 5 秒仍在窗口内；超过 5 秒只补状态。
        Assert.False(BellTimelineReconciliationPolicy.IsStale(Now, Now.AddMilliseconds(-4900)));
        Assert.False(BellTimelineReconciliationPolicy.IsStale(Now, Now.AddSeconds(-5)));
        Assert.True(BellTimelineReconciliationPolicy.IsStale(Now, Now.AddMilliseconds(-5100)));
        Assert.True(BellTimelineReconciliationPolicy.IsStale(Now, Now.AddMinutes(-3)));
        Assert.False(BellTimelineReconciliationPolicy.IsStale(Now, Now));
    }
}
