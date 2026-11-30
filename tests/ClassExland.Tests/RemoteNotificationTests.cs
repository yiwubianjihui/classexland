using System.Text;
using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

public class RemoteNotificationTests
{
    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "cx-remote-notify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public void Notify_仅成功且版本变化时发送_默认十分钟冷却且跨实例持久化()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = new RemoteConfigStore(paths);
            Assert.True(config.Save(new RemoteConfig { Loopback = new LoopbackWebConfig { Enabled = true } }));
            var state = new RemoteStateStore(paths);
            var audit = new RemoteAuditLogger(paths);
            var now = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
            var clock = new MutableTimeProvider(now);
            var sent = new List<string>();
            var url = "http://127.0.0.1:18765/?token=local-only-token";
            var service = NewService(paths, state, audit, sent, clock, () => url);

            Assert.False(service.NotifyConfigurationApplied(false, true, "v1"));
            Assert.False(service.NotifyConfigurationApplied(true, false, "v1"));
            Assert.False(service.NotifyConfigurationApplied(true, true, " "));
            Assert.Empty(sent);

            Assert.True(service.NotifyConfigurationApplied(true, true, "v1"));
            Assert.Single(sent);
            Assert.NotNull(state.LoadLastNotificationAt());

            clock.UtcNow = now.AddMinutes(9);
            Assert.False(service.NotifyConfigurationApplied(true, true, "v2"));
            var restarted = NewService(paths, state, audit, sent, clock, () => url);
            Assert.False(restarted.NotifyConfigurationApplied(true, true, "v3"));

            clock.UtcNow = now.AddMinutes(10);
            Assert.True(restarted.NotifyConfigurationApplied(true, true, "v4"));
            Assert.Equal(2, sent.Count);
            Assert.Contains("activationType", sent[0]);
            Assert.Contains("protocol", sent[0]);
            Assert.DoesNotContain("local-only-token", sent[0], StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Notify_看板地址不安全或为空时不发送也不进入冷却()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = new RemoteConfigStore(paths);
            Assert.True(config.Save(new RemoteConfig { Loopback = new LoopbackWebConfig { Enabled = true } }));
            var state = new RemoteStateStore(paths);
            var sent = new List<string>();
            foreach (var url in new[]
                     {
                         "", "https://127.0.0.1:18765/?token=x", "http://example.com/?token=x",
                         "http://127.0.0.1:80/?token=x", "http://localhost:18765/?token=x",
                         "http://127.0.0.1:18765/admin?token=x", "file:///C:/Windows/notepad.exe"
                     })
            {
                var service = NewService(paths, state, new RemoteAuditLogger(paths), sent,
                    new MutableTimeProvider(DateTimeOffset.UtcNow), () => url);
                Assert.False(service.NotifyConfigurationApplied(true, true, "v1"));
            }
            Assert.Empty(sent);
            Assert.Null(state.LoadLastNotificationAt());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ToastScript_点击动作使用协议激活且不包含姓名()
    {
        const string url = "http://127.0.0.1:18765/?token=unit-test-token";
        var script = RemoteNotificationService.BuildToastScript("班级配置已更新", "远程配置版本 v1 已应用", url);
        var encoded = script.Split("FromBase64String('")[1].Split("')")[0];
        var action = Encoding.Unicode.GetString(Convert.FromBase64String(encoded));

        Assert.Equal(url, action);
        Assert.Contains("'activationType','protocol'", script);
        Assert.DoesNotContain("unit-test-token", script, StringComparison.Ordinal);
    }

    [Fact]
    public void State_通知冷却只存元数据不存看板URL()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var state = new RemoteStateStore(paths);
            Assert.True(state.TryMarkNotificationShown("v1"));
            var raw = File.ReadAllText(paths.Get("remote-state.json"));
            Assert.DoesNotContain("127.0.0.1", raw);
            Assert.DoesNotContain("token", raw, StringComparison.OrdinalIgnoreCase);
            using var doc = JsonDocument.Parse(raw);
            Assert.True(doc.RootElement.GetProperty("LastNotificationAt").GetDateTimeOffset() > DateTimeOffset.MinValue);
        }
        finally { Directory.Delete(root, true); }
    }

    private static RemoteNotificationService NewService(IPluginPaths paths, RemoteStateStore state,
        RemoteAuditLogger audit, List<string> sent, TimeProvider clock, Func<string> url)
        => new(state, new RemoteConfigStore(paths), paths, audit, url, sent.Add, clock);

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
