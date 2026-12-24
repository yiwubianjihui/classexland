using ClassExland.Features.Remote;
using Xunit;

namespace ClassExland.Tests;

public sealed class RemoteFingerprintTests
{
    [Fact]
    public void Settings运行时键不参与指纹()
    {
        var a = RemoteFingerprint.Hash(RemoteLocalSnapshot.CoreSettingsKey,
            "{\"IsSwapMode\":false,\"Scale\":0.75,\"Opacity\":0.5,\"CurrentComponentConfig\":\"Default\"}");
        var b = RemoteFingerprint.Hash(RemoteLocalSnapshot.CoreSettingsKey,
            "{\"CurrentComponentConfig\":\"offclass\",\"Opacity\":0.7,\"Scale\":1,\"IsSwapMode\":false}");
        Assert.Equal(a, b);
    }

    [Fact]
    public void 布局缓存字段与GUID大小写不参与指纹()
    {
        var a = RemoteFingerprint.Hash(RemoteLocalSnapshot.CoreLayoutsPrefix + "Default.json",
            "{\"Lines\":[{\"Children\":[{\"Id\":\"C4F2A8B1-9D37-4E6A-8B15-2F70D9A3C6E4\",\"LastWidthCache\":100,\"IsActive\":false}]}]}");
        var b = RemoteFingerprint.Hash(RemoteLocalSnapshot.CoreLayoutsPrefix + "Default.json",
            "{\"Lines\":[{\"Children\":[{\"Id\":\"c4f2a8b1-9d37-4e6a-8b15-2f70d9a3c6e4\",\"LastWidthCache\":168.666666,\"IsActive\":true}]}]}");
        Assert.Equal(a, b);
    }

    [Fact]
    public void 普通配置的真实变化仍会被识别()
    {
        Assert.NotEqual(
            RemoteFingerprint.Hash("layout.json", "{\"ClassEndDelaySeconds\":120}"),
            RemoteFingerprint.Hash("layout.json", "{\"ClassEndDelaySeconds\":180}"));
        Assert.NotEqual(
            RemoteFingerprint.Hash(RemoteLocalSnapshot.CoreSettingsKey, "{\"IsSwapMode\":false}"),
            RemoteFingerprint.Hash(RemoteLocalSnapshot.CoreSettingsKey, "{\"IsSwapMode\":true}"));
    }

    [Fact]
    public void 核心同步包含晚间食布局与紧凑倒计时布局()
    {
        Assert.Contains("dinnerbreak-countdown.json", RemoteLocalSnapshot.CoreLayoutFileNames);
        Assert.Contains("dinnerbreak.json", RemoteLocalSnapshot.CoreLayoutFileNames);
    }
}
