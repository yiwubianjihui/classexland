using ClassExland.Contracts;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClassExland.Tests;

/// <summary>远程通知/上传去重回归：review 模式下同一份副本不得反复上传或弹 Toast。</summary>
public class RemoteStatusDedupTests
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMinutes(5);
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    private const string Hash = "AAAAAAAAAAAAAAAA";

    [Fact]
    public void 待审内容即使超过节流窗口也不重复上传()
    {
        var reason = RemoteUploadDedup.Decide(
            Hash,
            Hash, Now.AddHours(-2),
            Hash, Now.AddHours(-2),
            Hash, force: false, Now, Throttle);

        Assert.Equal(UploadSkipReason.AlreadyPending, reason);
    }

    [Fact]
    public void 待审指纹不一致时按原有成功节流判定()
    {
        var inWindow = RemoteUploadDedup.Decide(
            Hash, Hash, Now.AddMinutes(-1), "", null,
            "BBBBBBBBBBBBBBBB", false, Now, Throttle);
        var expired = RemoteUploadDedup.Decide(
            Hash, Hash, Now.AddMinutes(-6), "", null,
            "BBBBBBBBBBBBBBBB", false, Now, Throttle);

        Assert.Equal(UploadSkipReason.UploadedThrottled, inWindow);
        Assert.Equal(UploadSkipReason.None, expired);
    }

    [Fact]
    public void 失败重试节流与手动上传绕过节流()
    {
        Assert.Equal(UploadSkipReason.AttemptThrottled, RemoteUploadDedup.Decide(
            Hash, "", null, Hash, Now.AddMinutes(-1), "", false, Now, Throttle));
        Assert.Equal(UploadSkipReason.None, RemoteUploadDedup.Decide(
            Hash, "", null, Hash, Now.AddMinutes(-1), Hash, force: true, Now, Throttle));
    }

    [Fact]
    public void 同一内容指纹跨合并窗口只通知一次()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var state = new RemoteStateStore(paths);
            var clock = new MutableTimeProvider(Now);
            var sent = new List<string>();
            var service = NewService(paths, state, sent, clock);

            Assert.True(service.NotifySyncCompleted("upload-pending", "v1", null, Hash));
            clock.UtcNow = Now.AddHours(1);
            Assert.False(service.NotifySyncCompleted("upload-pending", "v1", null, Hash));
            Assert.Single(sent);

            // 重启（新实例）后指纹仍在 state 里，仍不重复通知。
            var restarted = NewService(paths, state, sent, clock);
            Assert.False(restarted.NotifySyncCompleted("upload-pending", "v1", null, Hash));
            Assert.Single(sent);

            // 内容真的变了才允许再通知。
            Assert.True(restarted.NotifySyncCompleted("upload-pending", "v1", null, "CCCCCCCCCCCCCCCC"));
            Assert.Equal(2, sent.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 待审状态记录可跨实例读取并抑制重复通知()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var first = new RemoteStateStore(paths);
            Assert.True(first.MarkPendingUpload(Hash, "v1"));
            var (pendingHash, serverVersion) = new RemoteStateStore(paths).LoadPendingUpload();
            Assert.Equal(Hash, pendingHash);
            Assert.Equal("v1", serverVersion);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 本机内容与待审指纹一致时状态为待审()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = new RemoteConfigStore(paths);
            Assert.True(config.Save(new RemoteConfig
            {
                Enabled = true,
                ServerUrl = "https://example.invalid/api",
                BearerToken = "unit-test-token"
            }));
            File.WriteAllText(paths.Get(ConfigFiles.Bell), "{}");

            var state = new RemoteStateStore(paths);
            // 与模块一致：remote.json 没开核心同步，指纹只算七个插件配置。
            var hash = RemoteLocalSnapshot.CombineHash(
                RemoteLocalSnapshot.HashAll(paths, includeCore: false));
            Assert.True(state.MarkPendingUpload(hash, "v1"));

            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
                .BuildServiceProvider();
            var audit = new RemoteAuditLogger(paths);
            var writer = new SafeConfigWriter(paths);
            var module = new RemoteSyncModule(config, state, audit, writer,
                new CoreConfigWriter(writer, new CorePaths(paths), audit), paths, services);

            Assert.Equal(SyncState.Pending, module.Status.SyncState);
            Assert.Equal("待审", module.Status.StatusText);

            // 本地内容变化后不再算同一份待审副本。
            File.WriteAllText(paths.Get(ConfigFiles.Bell), "{\"a\":1}");
            Assert.NotEqual(SyncState.Pending, module.Status.SyncState);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Toast关闭时只写审计不发送()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var sent = new List<string>();
            var service = new RemoteNotificationService(
                new RemoteStateStore(paths), new RemoteConfigStore(paths), paths,
                new RemoteAuditLogger(paths), () => "", sent.Add,
                new MutableTimeProvider(Now), toastAllowed: () => false);

            Assert.False(service.NotifySyncCompleted("upload-pending", "v1", null, Hash));
            Assert.False(service.NotifyConfigurationApplied(true, true, "v1"));
            Assert.Empty(sent);
            Assert.Contains("notify-suppressed", File.ReadAllText(paths.AuditLogPath));
        }
        finally { Directory.Delete(root, true); }
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "cx-remote-status-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static RemoteNotificationService NewService(IPluginPaths paths, RemoteStateStore state,
        List<string> sent, MutableTimeProvider clock)
        => new(state, new RemoteConfigStore(paths), paths, new RemoteAuditLogger(paths),
            () => "", sent.Add, clock);

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
