using ClassExland.Updater;
using Xunit;

namespace ClassExland.Tests;

public class PluginUpdateWindowTests
{
    [Theory]
    [InlineData("1.0.0-rc.2", "1.0.0-rc.10", -1)]
    [InlineData("1.0.0-rc.10", "1.0.0-rc.2", 1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("1.0.0", "1.0.0-rc.1", 1)]
    [InlineData("1.0.0-rc.1", "1.0.0-rc.1", 0)]
    public void 预发布版本按SemVer顺序比较(string left, string right, int expected)
        => Assert.Equal(expected, Math.Sign(UpdateProtocol.CompareVersions(left, right)));
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(UpdateTimeState.OnClass, false)]
    [InlineData(UpdateTimeState.PrepareOnClass, false)]
    [InlineData(UpdateTimeState.None, false)]
    [InlineData(UpdateTimeState.Breaking, true)]
    [InlineData(UpdateTimeState.AfterSchool, true)]
    public void 仅课间和放学允许自动更新(UpdateTimeState state, bool expected)
        => Assert.Equal(expected, UpdateWindowPolicy.CanApply(new(state, Now, null), false));

    [Theory]
    [InlineData(61, true)]
    [InlineData(60, false)]
    [InlineData(30, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void 预备铃前60秒保护边界(int seconds, bool expected)
        => Assert.Equal(expected, UpdateWindowPolicy.CanApply(new(UpdateTimeState.Breaking, Now, Now.AddSeconds(seconds)), false));

    [Fact]
    public void restartNow显式绕过保护但保留切换截止时间为空()
    {
        var snapshot = new UpdateScheduleSnapshot(UpdateTimeState.OnClass, Now, Now.AddSeconds(10));
        Assert.True(UpdateWindowPolicy.CanApply(snapshot, true));
        Assert.Null(UpdateWindowPolicy.GetSwitchDeadline(snapshot, true));
        Assert.Equal(Now.AddSeconds(-50), UpdateWindowPolicy.GetSwitchDeadline(snapshot, false));
    }
}
