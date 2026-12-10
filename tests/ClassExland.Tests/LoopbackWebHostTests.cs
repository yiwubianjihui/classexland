using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Bridge;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClassExland.Tests;

public sealed class LoopbackWebHostTests : IDisposable
{
    private static readonly string VersionId = new('a', 64);
    private static readonly object DiscoveryGate = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cx-loopback-" + Guid.NewGuid().ToString("N"));
    private readonly string _discoveryPath = BridgeEndpoint.DiscoverFilePath;
    private readonly byte[]? _savedDiscovery;
    private readonly bool _hadDiscovery;
    private readonly ServiceProvider _provider;
    private readonly LoopbackWebHost _host;
    private readonly HttpClient _http = new();
    private readonly FakeRemoteSync _remote = new();
    private readonly string _token;

    public LoopbackWebHostTests()
    {
        lock (DiscoveryGate)
        {
            _hadDiscovery = File.Exists(_discoveryPath);
            if (_hadDiscovery) _savedDiscovery = File.ReadAllBytes(_discoveryPath);
        }

        var paths = new PluginPaths(_root);
        var services = new ServiceCollection();
        services.AddSingleton<IPluginPaths>(paths);
        services.AddSingleton<FileStore>();
        services.AddSingleton<CommandAudit>();
        services.AddSingleton<HostIpcProbe>();
        services.AddSingleton<BridgeEndpoint>();
        services.AddSingleton<SafeConfigWriter>();
        services.AddSingleton<CommandDispatcher>();
        services.AddSingleton<IRemoteSyncService>(_remote);
        services.AddSingleton<ILogger<CommandDispatcher>>(_ => NullLogger<CommandDispatcher>.Instance);
        services.AddSingleton<ILogger<LoopbackWebHost>>(_ => NullLogger<LoopbackWebHost>.Instance);
        services.AddSingleton<LoopbackWebHost>();
        _provider = services.BuildServiceProvider();

        var endpoint = _provider.GetRequiredService<BridgeEndpoint>();
        _token = endpoint.Ensure().Token;
        _host = _provider.GetRequiredService<LoopbackWebHost>();
        var url = _host.StartAsync(18765).GetAwaiter().GetResult();
        _http.BaseAddress = new Uri($"http://127.0.0.1:{_host.Port}/");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        _http.Timeout = TimeSpan.FromSeconds(10);
        Assert.Contains("127.0.0.1", url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 页面与状态API_要求桥令牌且响应不嵌入令牌()
    {
        _http.DefaultRequestHeaders.Authorization = null;
        var denied = await _http.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong");
        var wrong = await _http.GetAsync("/");
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        var page = await _http.GetAsync("/");
        var html = await page.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("id=\"versionCard\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"argsEditor\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain(_token, html, StringComparison.Ordinal);
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
        Assert.Contains("frame-ancestors 'none'", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);

        var status = await GetDataAsync("/api/status");
        Assert.True(status.TryGetProperty("now", out _));
    }

    [Fact]
    public async Task 命令API_拒绝白名单外命令并记录脱敏审计()
    {
        foreach (var command in new[] { "shell", "migrate", "backup.restore" })
        {
            var response = await PostCommandAsync(command, new { hmacSecret = "audit-hmac-secret", token = "ignored-token" }, apply: true);
            Assert.False(response.Json!.Value.GetProperty("ok").GetBoolean());
            Assert.Equal(ExitCodes.Security, response.Json.Value.GetProperty("data").GetProperty("exitCode").GetInt32());
        }

        foreach (var file in new[] { ConfigFiles.Remote, "../bridge.json", ConfigFiles.Bridge })
        {
            var response = await PostCommandAsync(CommandNames.Config.Get, new { file });
            Assert.Equal(ExitCodes.Security, GetPayload(response.Json!.Value).GetProperty("exitCode").GetInt32());
        }

        var audit = await File.ReadAllTextAsync(Path.Combine(_root, "audit.log"));
        Assert.Contains("\"command\":\"shell\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"command\":\"migrate\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"source\":\"web\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"hmacSecret\":\"***\"", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("audit-hmac-secret", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("ignored-token", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 高危上传_缺少确认不执行_确认后经过同一审计()
    {
        var denied = await PostCommandAsync(CommandNames.Remote.Upload, new { }, apply: true);
        Assert.False(denied.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.Equal(0, _remote.UploadCalls);

        var accepted = await PostCommandAsync(CommandNames.Remote.Upload, new { confirm = "yes" }, apply: true);
        Assert.True(accepted.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.Equal(1, _remote.UploadCalls);

        var audit = await File.ReadAllTextAsync(Path.Combine(_root, "audit.log"));
        Assert.Contains("\"command\":\"remote.upload\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"apply\":true", audit, StringComparison.Ordinal);
        Assert.Contains("\"source\":\"web\"", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 手动配置节点_高危确认后通过安全写入器生效并审计()
    {
        var path = Path.Combine(_root, ConfigFiles.Bell);
        File.WriteAllText(path, """{"defaultPrepSeconds":100,"items":[]}""");

        var denied = await PostCommandAsync(CommandNames.Config.Set, new { file = ConfigFiles.Bell, path = "defaultPrepSeconds", value = 140 }, apply: true);
        Assert.False(denied.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.Contains("100", File.ReadAllText(path), StringComparison.Ordinal);

        var applied = await PostCommandAsync(CommandNames.Config.Set, new { file = ConfigFiles.Bell, path = "defaultPrepSeconds", value = 140, confirm = "yes" }, apply: true);
        Assert.True(applied.Json!.Value.GetProperty("ok").GetBoolean(), applied.Body);
        Assert.Contains("140", File.ReadAllText(path), StringComparison.Ordinal);
        var audit = await File.ReadAllTextAsync(Path.Combine(_root, "audit.log"));
        Assert.Contains("\"command\":\"config.set\"", audit, StringComparison.Ordinal);
        Assert.Contains("\"source\":\"web\"", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 远程状态与上传错误_不泄露桥令牌Bearer或HMAC()
    {
        File.WriteAllText(Path.Combine(_root, ConfigFiles.Remote), """
            {
              "ServerUrl": "https://example.com/?token=config-query-secret",
              "BearerToken": "config-bearer-secret",
              "HmacSecret": "config-hmac-secret",
              "Nested": { "Authorization": "config-auth-secret" }
            }
            """);

        var response = await _http.GetAsync("/api/remote");
        var body = await response.Content.ReadAsStringAsync();
        foreach (var secret in new[]
        {
            _token, "config-query-secret", "config-bearer-secret", "config-hmac-secret",
            "config-auth-secret", "status-bearer-secret", "status-message-secret"
        })
            Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
        Assert.Contains("***", body, StringComparison.Ordinal);

        _remote.UploadOk = false;
        _remote.UploadMessage = "upload failed token=upload-token-secret";
        var upload = await PostCommandAsync(CommandNames.Remote.Upload, new { confirm = "yes" }, apply: true);
        Assert.False(upload.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.DoesNotContain("upload-token-secret", upload.Body, StringComparison.Ordinal);
        Assert.Contains("***", upload.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 版本API_列出安全快照_diff排除密钥并拒绝路径穿越()
    {
        File.WriteAllText(Path.Combine(_root, ConfigFiles.Bell), """{"defaultPrepSeconds":180,"items":[]}""");
        var snapshot = Path.Combine(_root, "Backups", "full-test.zip");
        using (var zip = ZipFile.Open(snapshot, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry(ConfigFiles.Bell).Open()))
                writer.Write("""{"defaultPrepSeconds":120,"items":[]}""");
            using (var writer = new StreamWriter(zip.CreateEntry(ConfigFiles.Bridge).Open()))
                writer.Write("""{"token":"snapshot-token-secret"}""");
            using (var writer = new StreamWriter(zip.CreateEntry(ConfigFiles.Remote).Open()))
                writer.Write("""{"hmacSecret":"snapshot-hmac-secret"}""");
        }

        var versions = await GetDataAsync("/api/versions");
        Assert.True(versions.GetProperty("remote").GetProperty("historyAvailable").GetBoolean());
        Assert.Contains(versions.GetProperty("localVersions").EnumerateArray(), x => x.GetProperty("id").GetString() == "full-test.zip");

        var diff = await PostCommandAsync(CommandNames.Config.VersionDiff, new { version = "full-test.zip" });
        Assert.True(diff.Json!.Value.GetProperty("ok").GetBoolean());
        var data = GetPayload(diff.Json.Value);
        Assert.Equal(1, data.GetProperty("changedCount").GetInt32());
        var file = Assert.Single(data.GetProperty("diffs").EnumerateArray());
        Assert.Equal(ConfigFiles.Bell, file.GetProperty("file").GetString());
        Assert.Contains("180", file.GetProperty("diff").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("snapshot-token-secret", diff.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("snapshot-hmac-secret", diff.Body, StringComparison.Ordinal);

        var traversal = await PostCommandAsync(CommandNames.Config.VersionDiff, new { version = "../full-test.zip" });
        Assert.False(traversal.Json!.Value.GetProperty("ok").GetBoolean());

        var preview = await PostCommandAsync(CommandNames.Config.Rollback, new { version = "full-test.zip" }, apply: false, dryRun: true);
        Assert.True(preview.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.Contains("bell.json", GetPayload(preview.Json.Value).GetProperty("files").EnumerateArray().Select(x => x.GetString())!);
        Assert.Contains("180", File.ReadAllText(Path.Combine(_root, ConfigFiles.Bell)), StringComparison.Ordinal);

        var denied = await PostCommandAsync(CommandNames.Config.Rollback, new { version = "full-test.zip" }, apply: true);
        Assert.False(denied.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.Contains("180", File.ReadAllText(Path.Combine(_root, ConfigFiles.Bell)), StringComparison.Ordinal);

        var applied = await PostCommandAsync(CommandNames.Config.Rollback, new { version = "full-test.zip", confirm = "yes" }, apply: true);
        Assert.True(applied.Json!.Value.GetProperty("ok").GetBoolean(), applied.Body);
        Assert.Contains("120", File.ReadAllText(Path.Combine(_root, ConfigFiles.Bell)), StringComparison.Ordinal);
        Assert.Contains("\"command\":\"config.rollback\"", await File.ReadAllTextAsync(Path.Combine(_root, "audit.log")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BellSet_对已存在但被关闭的槽位一并置为启用()
    {
        // 1.0.0.45 起 bell.set 同时写 enabled=true：只改 prepSeconds 会让之前关掉的节继续不响铃。
        var slotKey = "11111111-2222-3333-4444-555555555555|08:00:00|08:40:00";
        var path = Path.Combine(_root, ConfigFiles.Bell);
        File.WriteAllText(path, "[{\"id\":\"" + slotKey + "\",\"prepSeconds\":90,\"enabled\":false}]");

        var preview = await PostCommandAsync("bell.set", new { slot = slotKey, prep = 150 }, apply: false, dryRun: true);
        Assert.True(preview.Json!.Value.GetProperty("ok").GetBoolean(), preview.Body);
        Assert.True(GetPayload(preview.Json.Value).GetProperty("enabled").GetBoolean(), preview.Body);

        var applied = await PostCommandAsync("bell.set", new { slot = slotKey, prep = 150 }, apply: true);
        Assert.True(applied.Json!.Value.GetProperty("ok").GetBoolean(), applied.Body);

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var item = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal(150, item.GetProperty("prepSeconds").GetInt32());
        Assert.True(item.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Remote历史接口_可见时支持diff且回滚仍需确认()
    {
        var versions = await GetDataAsync("/api/versions");
        Assert.True(versions.GetProperty("remote").GetProperty("historyAvailable").GetBoolean());
        Assert.Contains(versions.GetProperty("remote").GetProperty("versions").EnumerateArray(), x => x.GetProperty("id").GetString() == VersionId);

        var diff = await PostCommandAsync(CommandNames.Remote.VersionDiff, new { from = VersionId, to = new string('b', 64) });
        Assert.True(diff.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.Equal(1, _remote.DiffCalls);

        var denied = await PostCommandAsync(CommandNames.Remote.Rollback, new { version = VersionId }, apply: true);
        Assert.False(denied.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.Equal(0, _remote.RollbackCalls);

        var accepted = await PostCommandAsync(CommandNames.Remote.Rollback, new { version = VersionId, confirm = "yes" }, apply: true);
        Assert.True(accepted.Json!.Value.GetProperty("ok").GetBoolean());
        Assert.Equal(1, _remote.RollbackCalls);
    }

    [Fact]
    public async Task 请求校验_非法JSON参数类型与冲突模式返回400()
    {
        var malformed = await PostRawAsync("{");
        Assert.Equal((int)HttpStatusCode.BadRequest, malformed.Status);

        var wrongArgs = await PostRawAsync("""{"command":"status","args":[]}""");
        Assert.Equal((int)HttpStatusCode.BadRequest, wrongArgs.Status);

        var conflicting = await PostRawAsync("""{"command":"remote.sync","apply":true,"dryRun":true}""");
        Assert.Equal((int)HttpStatusCode.BadRequest, conflicting.Status);
    }

    private async Task<JsonElement> GetDataAsync(string path)
    {
        var response = await _http.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var root = JsonSerializer.Deserialize<JsonElement>(body);
        Assert.True(root.GetProperty("ok").GetBoolean(), body);
        return GetPayload(root);
    }

    private static JsonElement GetPayload(JsonElement response)
    {
        if (!response.TryGetProperty("data", out var envelope))
            throw new InvalidOperationException("响应缺少 data 字段：" + response.GetRawText());
        return envelope.TryGetProperty("data", out var data) ? data.Clone() : envelope.Clone();
    }

    private Task<(int Status, string Body, JsonElement? Json)> PostCommandAsync(
        string command, object args, bool apply = false, bool dryRun = false)
        => PostRawAsync(JsonSerializer.Serialize(new { command, args, apply, dryRun }));

    private async Task<(int Status, string Body, JsonElement? Json)> PostRawAsync(string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/api/command", content);
        var text = await response.Content.ReadAsStringAsync();
        JsonElement? json = null;
        if (response.Content.Headers.ContentType?.MediaType == "application/json")
            json = JsonSerializer.Deserialize<JsonElement>(text);
        return ((int)response.StatusCode, text, json);
    }

    public void Dispose()
    {
        _host.Stop();
        _http.Dispose();
        _provider.Dispose();
        lock (DiscoveryGate)
        {
            try
            {
                if (_hadDiscovery && _savedDiscovery is not null) File.WriteAllBytes(_discoveryPath, _savedDiscovery);
                else if (File.Exists(_discoveryPath)) File.Delete(_discoveryPath);
            }
            catch { /* 测试清理失败不掩盖断言 */ }
        }
        try { Directory.Delete(_root, recursive: true); } catch { /* 保留临时目录供排查 */ }
    }

    private sealed class FakeRemoteSync : IRemoteSyncService
    {
        public int UploadCalls { get; private set; }
        public int DiffCalls { get; private set; }
        public int RollbackCalls { get; private set; }
        public bool UploadOk { get; set; } = true;
        public string UploadMessage { get; set; } = "uploaded";

        public RemotePublicStatus Status => new()
        {
            Enabled = true,
            CanSync = true,
            ConfigurationVersion = "v9",
            ConfigurationETag = "etag-9",
            LastRunAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            LastSuccessfulSyncAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            Busy = false,
            LastOk = true,
            LastMessage = "Bearer status-bearer-secret token=status-message-secret",
            LocalDirty = false,
            LastConflict = "",
            LastSuccessfulUploadAt = DateTimeOffset.UtcNow.AddMinutes(-5)
        };

        public Task<string> SyncNowAsync() => Task.FromResult("""{"ok":true,"version":"v9","message":"synced"}""");
        public Task<string> PollOnceAsync() => Task.FromResult("""{"ok":true,"version":"v9","message":"polled"}""");
        public Task<string> UploadNowAsync()
        {
            UploadCalls++;
            return Task.FromResult(JsonSerializer.Serialize(new { ok = UploadOk, conflict = false, message = UploadMessage }));
        }

        public Task<string> ReloadRuntimeAsync()
            => Task.FromResult("""{"ok":true,"message":"reloaded"}""");

        // 与 Remote-dev 定稿的 IRemoteSyncService 版本契约一致。
        public Task<RemoteVersionPage> GetVersionsAsync(int offset = 0, int limit = 20, CancellationToken ct = default)
            => Task.FromResult(new RemoteVersionPage
            {
                Ok = true,
                Device = "test-device",
                CurrentVersion = "v9",
                Head = VersionId,
                Offset = offset,
                Limit = limit,
                Total = 1,
                Items = new[]
                {
                    new RemoteVersionEntry
                    {
                        Id = VersionId,
                        Version = "v1",
                        CreatedAt = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero),
                        Message = "first",
                        IsHead = true
                    }
                }
            });

        public Task<RemoteVersionDiff> GetVersionDiffAsync(string fromVersion, string toVersion, CancellationToken ct = default)
        {
            DiffCalls++;
            return Task.FromResult(new RemoteVersionDiff
            {
                Ok = true,
                FromVersion = fromVersion,
                ToVersion = toVersion,
                Changes = new Dictionary<string, string> { ["bell.json"] = "@@ -1 +1 @@" }
            });
        }

        public Task<RemoteRollbackResult> RollbackVersionAsync(RemoteRollbackRequest request, CancellationToken ct = default)
        {
            RollbackCalls++;
            return Task.FromResult(new RemoteRollbackResult
            {
                Ok = request.Confirm && request.ExpectedHead == VersionId,
                Version = "v10",
                CommitId = VersionId,
                Head = VersionId,
                Message = "published"
            });
        }
    }
}
