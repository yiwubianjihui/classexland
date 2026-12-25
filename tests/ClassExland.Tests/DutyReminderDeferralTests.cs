using ClassExland.Features.Duty.Reminders;
using Xunit;

namespace ClassExland.Tests;

public class DutyReminderDeferralTests
{
    private static readonly string[] EyeExerciseWindow = { "15:10-15:15" };

    [Fact]
    public void 下课提醒落在眼保健操窗口内时延后到窗口结束()
    {
        var hit = DutyReminderDeferral.TryGetDeferUntil(EyeExerciseWindow,
            new DateTime(2026, 12, 25, 15, 13, 0), out var until);

        Assert.True(hit);
        Assert.Equal(new DateTime(2026, 12, 25, 15, 15, 0), until);
    }

    [Theory]
    [InlineData(15, 9, 59, false)]
    [InlineData(15, 10, 0, true)]
    [InlineData(15, 14, 59, true)]
    [InlineData(15, 15, 0, false)]
    public void 延后窗口左闭右开(int hour, int minute, int second, bool expected)
    {
        var hit = DutyReminderDeferral.TryGetDeferUntil(EyeExerciseWindow,
            new DateTime(2026, 12, 25, hour, minute, second), out _);
        Assert.Equal(expected, hit);
    }

    [Fact]
    public void 空或非法配置不延后()
    {
        var now = new DateTime(2026, 12, 25, 15, 13, 0);
        Assert.False(DutyReminderDeferral.TryGetDeferUntil(null, now, out _));
        Assert.False(DutyReminderDeferral.TryGetDeferUntil(new[] { "", "15:10", "15:15-15:10" }, now, out _));
    }
}
