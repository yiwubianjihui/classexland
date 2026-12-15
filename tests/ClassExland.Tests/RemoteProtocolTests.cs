using System.Net;
using System.Reflection;
using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClassExland.Tests;

public class RemoteProtocolTests
{
    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "cx-remote-protocol-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static RemoteConfigStore SaveConfig(IPluginPaths paths, bool enabled = true)
    {
        var store = new RemoteConfigStore(paths);
        Assert.True(store.Save(new RemoteConfig
        {
            Enabled = enabled,
            ServerUrl = "https://station.example",
            DeviceName = "测试设备",
            BearerToken = "test-bearer-not-a-real-token",
            HmacSecret = "test-hmac-not-a-real-secret",
            Loopback = new LoopbackWebConfig { Enabled = false }
        }));
        return store;
    }

    private static RemoteSyncModule CreateModule(IPluginPaths paths, RemoteConfigStore config,
        ICommandDispatcher? dispatcher = null)
    {
        var services = new ServiceCollection();
        if (dispatcher is not null) services.AddSingleton(dispatcher);
        var provider = services.BuildServiceProvider();
        var audit = new RemoteAuditLogger(paths);
        return new RemoteSyncModule(config, new RemoteStateStore(paths), audit,
            new SafeConfigWriter(paths), new CoreConfigWriter(new SafeConfigWriter(paths), new CorePaths(paths), audit),
            paths, provider);
    }

    [Fact]
    public async Task DisabledMarker_阻止同步轮询与上传且状态为停用()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = SaveConfig(paths);
            File.WriteAllText(paths.Get("remote.disabled"), "test");
            var module = CreateModule(paths, config);

            Assert.Equal(SyncState.Disabled, module.Status.SyncState);
            Assert.True(module.Status.DisabledByMarker);
            Assert.False(module.Status.CanSync);
            Assert.False(ReadOk(await module.SyncNowAsync()));
            Assert.False(ReadOk(await module.PollOnceAsync()));
            Assert.False(ReadOk(await module.UploadNowAsync()));
            Assert.False((await module.UploadLocalAsync(config.Load(), "test")).Ok);
            Assert.False((await module.SyncOnceAsync(config.Load())).Ok);
            Assert.False((await module.PollAsync(config.Load())).Ok);
            Assert.Equal("已停用", module.Status.StatusText);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task EnabledFalse_与DisableEnable开关一致生效()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = SaveConfig(paths, enabled: false);
            var module = CreateModule(paths, config);
            Assert.Equal(SyncState.Disabled, module.Status.SyncState);
            Assert.False(ReadOk(await module.SyncNowAsync()));

            Assert.True(module.Enable());
            Assert.True(config.Load().Enabled);
            Assert.False(File.Exists(paths.Get("remote.disabled")));

            Assert.True(module.Disable());
            Assert.False(config.Load().Enabled);
            Assert.True(File.Exists(paths.Get("remote.disabled")));
            Assert.Equal(SyncState.Disabled, module.Status.SyncState);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Status_强类型且所有消息与版本字段均脱敏()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = SaveConfig(paths);
            var cfg = config.Load();
            var module = CreateModule(paths, config);
            var report = new SyncReport { Ok = false, Version = cfg.BearerToken, ETag = cfg.HmacSecret };
            report.Add($"Authorization: Bearer {cfg.BearerToken}; token={cfg.Loopback.Token} hmac={cfg.HmacSecret}");
            typeof(RemoteSyncModule).GetMethod("SetLast", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(module, new object[] { report });

            var status = module.Status;
            Assert.Equal(SyncState.Failed, status.SyncState);
            Assert.Equal("同步失败", status.StatusText);
            var json = JsonSerializer.Serialize(status, RemoteJson.Options);
            Assert.DoesNotContain(cfg.BearerToken, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(cfg.HmacSecret, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("test-bearer", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("test-hmac", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[REDACTED]", json);
            Assert.DoesNotContain("\"BearerToken\"", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"HmacSecret\"", json, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true, "同步失败并回滚")]
    [InlineData(false, "拉取清单异常")]
    public async Task 后台清单失败_保留原始错误且不上传本机差异(bool startup, string expectedMessage)
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = SaveConfig(paths);
            var cfg = config.Load();
            cfg.AutoUpload = true;
            // 在创建请求时失败，测试无需监听端口或请求真实服务。
            cfg.FetchTimeoutSeconds = 0;
            var state = new RemoteStateStore(paths);
            var baseline = new Dictionary<string, string>
            {
                [ConfigFiles.Bell] = RemoteLocalSnapshot.Hash("{\"interval\":60}")
            };
            Assert.True(state.SaveApplied("v1", "etag-1", "head-1", baseline));
            File.WriteAllText(paths.Get(ConfigFiles.Bell), "{\"interval\":90}");
            var module = CreateModule(paths, config);
            var tick = typeof(RemoteSyncModule).GetMethod("SyncTickAsync",
                BindingFlags.NonPublic | BindingFlags.Instance)!;

            await (Task)tick.Invoke(module, new object[] { cfg, CancellationToken.None, startup })!;

            var status = module.Status;
            Assert.Equal(SyncState.Failed, status.SyncState);
            Assert.Contains(expectedMessage, status.LastMessage);
            Assert.NotNull(status.LastRunAt);
            Assert.Equal("v1", status.ConfigurationVersion);
            Assert.Empty(state.LoadUploadAttempt().Hash);
            Assert.Equal("{\"interval\":90}", File.ReadAllText(paths.Get(ConfigFiles.Bell)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task 指令失败异常不确认_成功后才去重且重试可执行()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = SaveConfig(paths);
            var dispatcher = new SequencedDispatcher(false, true);
            var module = CreateModule(paths, config, dispatcher);
            var state = new RemoteStateStore(paths);
            var command = new RemoteCommand { Id = "command-1", Command = "bell.list" };

            var first = await ExecuteAsync(module, command);
            Assert.Equal(1, first.FailedCommandCount);
            Assert.Empty(state.LoadAppliedCommandIds());

            var second = await ExecuteAsync(module, command);
            Assert.Equal(0, second.FailedCommandCount);
            Assert.Contains("command-1", state.LoadAppliedCommandIds());
            Assert.Equal(2, dispatcher.Calls);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task 指令异常不确认且报告失败()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = SaveConfig(paths);
            var module = CreateModule(paths, config, new ThrowingDispatcher());
            var report = await ExecuteAsync(module,
                new RemoteCommand { Id = "throws", Command = "bell.list" });

            Assert.Equal(1, report.FailedCommandCount);
            Assert.Empty(new RemoteStateStore(paths).LoadAppliedCommandIds());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task 版本API_停用与错误参数在发请求前失败()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = SaveConfig(paths);
            File.WriteAllText(paths.Get("remote.disabled"), "test");
            var module = CreateModule(paths, config);

            Assert.False((await module.GetVersionsAsync()).Ok);
            Assert.False((await module.GetVersionDiffAsync("a", "b")).Ok);
            Assert.False((await module.RollbackVersionAsync(new RemoteRollbackRequest
            {
                Device = "测试设备", TargetVersion = new string('a', 64),
                ExpectedHead = new string('b', 64), Confirm = false
            })).Ok);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Snapshot_纳入activityOptions并读取原文和备份路径()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            File.WriteAllText(paths.Get("activity-options.json"), "{\"Enabled\":true}");
            File.WriteAllText(paths.Get(ConfigFiles.Remote), "{\"BearerToken\":\"must-not-sync\"}");

            Assert.Contains("activity-options.json", RemoteLocalSnapshot.ReadAll(paths).Keys);
            Assert.Contains("activity-options.json",
                RemoteLocalSnapshot.HashAll(paths, includeCore: true).Keys);
            Assert.Contains(paths.Get("activity-options.json"),
                RemoteLocalSnapshot.AllLocalPaths(paths, includeCore: true));
            Assert.DoesNotContain(ConfigFiles.Remote, RemoteLocalSnapshot.ReadAll(paths).Keys);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void State_记录成功同步上传时间且文件不含令牌()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(root);
            var config = SaveConfig(paths);
            var state = new RemoteStateStore(paths);
            Assert.True(state.SaveApplied("v1", "e1", "h1", new Dictionary<string, string>()));
            Assert.True(state.SaveUploaded("h2", "v2", new Dictionary<string, string>()));

            Assert.NotNull(state.LoadLastSuccessfulSyncAt());
            Assert.NotNull(state.LoadLastSuccessfulUploadAt());
            Assert.Equal("v2", state.LoadServerVersion());
            var raw = File.ReadAllText(paths.Get("remote-state.json"));
            Assert.DoesNotContain(config.Load().BearerToken, raw);
            Assert.DoesNotContain(config.Load().HmacSecret, raw);
            Assert.DoesNotContain("WebUrl", raw);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void VersionApiUrl_正确拼接分页且不把令牌放进URL()
    {
        var cfg = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://station.example", ManifestPath = "/remote/manifest.php",
            DeviceName = "初一 2班", BearerToken = "url-secret"
        });
        var url = RemoteEndpoints.BuildVersionApiUrl(cfg, cfg.ServerUrl, "history",
            new Dictionary<string, string?> { ["offset"] = "20", ["limit"] = "10" });
        Assert.Equal("https://station.example/remote/api.php?resource=history&device=%E5%88%9D%E4%B8%80%202%E7%8F%AD&offset=20&limit=10", url);
        Assert.DoesNotContain("url-secret", url);
    }

    [Fact]
    public void 已确认指令ID超过200条后不淘汰旧记录()
    {
        var root = NewRoot();
        try
        {
            var state = new RemoteStateStore(new PluginPaths(root));
            for (var i = 0; i < 205; i++)
                Assert.True(state.MarkCommandApplied("command-" + i));
            var ids = state.LoadAppliedCommandIds();
            Assert.Equal(205, ids.Count);
            Assert.Contains("command-0", ids);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void PublicData_删除敏感键并脱敏Bearer与键值对()
    {
        var cfg = new RemoteConfig { BearerToken = "value-secret", HmacSecret = "hmac-secret" };
        using var doc = JsonDocument.Parse("{\"token\":\"x\",\"nested\":{\"hmacSecret\":\"y\"},\"message\":\"Bearer value-secret password=abc\"}");
        var sanitized = RemotePublicData.SanitizeObject(doc.RootElement, cfg);
        var text = sanitized.GetRawText();
        Assert.DoesNotContain("value-secret", text);
        Assert.DoesNotContain("hmac-secret", text);
        Assert.DoesNotContain("\"token\"", text);
        Assert.DoesNotContain("\"hmacSecret\"", text);
        Assert.Contains("[REDACTED]", text);
        Assert.True(RemotePublicData.IsSensitiveKey("BearerToken"));
        Assert.True(RemotePublicData.IsSensitiveKey("hmac_secret"));
        Assert.False(RemotePublicData.IsSensitiveKey("ConfigurationVersion"));
    }

    private static bool ReadOk(string json)
        => JsonDocument.Parse(json).RootElement.GetProperty("ok").GetBoolean();

    private static async Task<SyncReport> ExecuteAsync(RemoteSyncModule module, RemoteCommand command)
    {
        var report = new SyncReport();
        var task = (Task)typeof(RemoteSyncModule)
            .GetMethod("ExecuteCommandsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(module, new object[]
            {
                new[] { command },
                new RemoteConfig { Enabled = true, ServerUrl = "https://station.example", BearerToken = "test" },
                report, CancellationToken.None
            })!;
        await task;
        return report;
    }

    private sealed class SequencedDispatcher(params bool[] results) : ICommandDispatcher
    {
        private int _index;
        public int Calls { get; private set; }
        public Task<CommandResult> ExecuteAsync(CommandRequest request, CancellationToken ct = default)
        {
            Calls++;
            var ok = results[Math.Min(_index++, results.Length - 1)];
            return Task.FromResult(new CommandResult(ok, ok ? "ok" : "simulated failure"));
        }
    }

    private sealed class ThrowingDispatcher : ICommandDispatcher
    {
        public Task<CommandResult> ExecuteAsync(CommandRequest request, CancellationToken ct = default)
            => throw new InvalidOperationException("simulated dispatcher exception");
    }
}
