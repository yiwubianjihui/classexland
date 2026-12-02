using ClassExland.Features.Bell;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// KeepAwake 配置项：默认开启（宿主机每天 07:15 自动睡眠会跳过整个上午），
/// 并且必须能通过 bell-options.json 持久化，否则远程下发/重启后失效。
/// </summary>
public sealed class BellKeepAwakeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cx-keepawake-" + Guid.NewGuid().ToString("N"));

    public BellKeepAwakeTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* 临时目录清理失败不影响断言 */ }
    }

    [Fact]
    public void 默认开启防休眠()
    {
        var settings = new BellSettings(new PluginPaths(_root));

        Assert.True(settings.KeepAwake);
    }

    [Fact]
    public void 关闭后写入bell_options并重新读取()
    {
        var settings = new BellSettings(new PluginPaths(_root));
        settings.KeepAwake = false;

        var json = File.ReadAllText(Path.Combine(_root, "bell-options.json"));
        Assert.Contains("\"KeepAwake\": false", json);

        var reloaded = new BellSettings(new PluginPaths(_root));
        Assert.False(reloaded.KeepAwake);
    }
}
