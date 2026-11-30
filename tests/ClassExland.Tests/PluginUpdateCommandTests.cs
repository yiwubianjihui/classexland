using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Bridge;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClassExland.Tests;

public sealed class PluginUpdateCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cx-plugin-command-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _provider;
    private readonly CommandDispatcher _dispatcher;
    private readonly FakePluginUpdateService _update = new();

    public PluginUpdateCommandTests()
    {
        var paths = new PluginPaths(_root);
        var services = new ServiceCollection();
        services.AddSingleton<IPluginPaths>(paths);
        services.AddSingleton<Features.Update.IPluginUpdateService>(_update);
        _provider = services.BuildServiceProvider();
        _dispatcher = new CommandDispatcher(_provider, paths, new FileStore(paths), new CommandAudit(paths),
            new HostIpcProbe(_provider), NullLogger<CommandDispatcher>.Instance);
    }

    [Fact]
    public async Task 更新命令_必须Apply且二次确认()
    {
        var noApply = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Update, apply: false, dryRun: false));
        var noConfirm = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Update, apply: true, dryRun: false));
        var wrongConfirm = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Update, apply: true, dryRun: false,
            new Dictionary<string, string?> { ["confirm"] = "no" }));

        Assert.False(noApply.Ok);
        Assert.Contains("--yes", noApply.Message);
        Assert.False(noConfirm.Ok);
        Assert.Contains("--confirm yes", noConfirm.Message);
        Assert.False(wrongConfirm.Ok);
        Assert.Equal(0, _update.UpdateCalls);
        Assert.Equal(0, _update.ApplyCalls);
    }

    [Fact]
    public async Task 更新预览_不调用更新服务且拒绝未知重启方式()
    {
        var preview = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Update, apply: false, dryRun: true,
            new Dictionary<string, string?> { ["restart"] = "now" }));
        var invalid = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Update, apply: true, dryRun: false,
            new Dictionary<string, string?> { ["confirm"] = "yes", ["restart"] = "later" }));

        Assert.True(preview.Ok);
        Assert.Contains("未下载", preview.Message);
        Assert.False(invalid.Ok);
        Assert.Equal(0, _update.UpdateCalls);
        Assert.Equal(0, _update.ApplyCalls);
    }

    [Fact]
    public async Task 立即更新_总是Apply且传递RestartNow()
    {
        _update.Status = new Features.Update.PluginUpdateStatus
        {
            CurrentVersion = "1.0.0.21", LatestVersion = "1.0.0.22", Stage = Features.Update.PluginUpdateStage.Available
        };

        var result = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Update, apply: true, dryRun: false,
            new Dictionary<string, string?> { ["confirm"] = "yes", ["restart"] = "now" }));

        Assert.True(result.Ok, result.Message);
        Assert.Equal(1, _update.UpdateCalls);
        Assert.True(_update.LastApply);
        Assert.True(_update.LastRestartNow);
        Assert.Equal(0, _update.ApplyCalls);
    }

    [Fact]
    public async Task 已暂存更新_立即重启走ApplyStaged()
    {
        _update.Status = new Features.Update.PluginUpdateStatus
        {
            CurrentVersion = "1.0.0.22", LatestVersion = "1.0.0.22", Stage = Features.Update.PluginUpdateStage.RestartPending
        };

        var result = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Update, apply: true, dryRun: false,
            new Dictionary<string, string?> { ["confirm"] = "yes", ["restart"] = "now" }));

        Assert.True(result.Ok, result.Message);
        Assert.Equal(0, _update.UpdateCalls);
        Assert.Equal(1, _update.ApplyCalls);
        Assert.True(_update.LastRestartNow);
    }

    [Fact]
    public async Task 检查命令_只读且不下载()
    {
        _update.CheckResult = new Features.Update.PluginUpdateCheckResult { Ok = false, Message = "检查失败" };

        var result = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Check, apply: true, dryRun: false));

        Assert.False(result.Ok);
        Assert.Equal(1, _update.CheckCalls);
        Assert.Equal(0, _update.UpdateCalls);
    }

    [Fact]
    public async Task 状态输出_隐藏令牌服务器地址与含令牌路径()
    {
        const string secret = "path-secret-token";
        _update.Status = new Features.Update.PluginUpdateStatus
        {
            CurrentVersion = "1.0.0.21",
            LatestVersion = "1.0.0.22",
            Stage = Features.Update.PluginUpdateStage.Applying,
            LastError = $@"failed C:\cache\{secret}\ClassExland.cipx token={secret} https://station.example/update"
        };

        var result = await _dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Status));
        var text = JsonSerializer.Serialize(result);

        Assert.True(result.Ok, result.Message);
        Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("station.example", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ClassExland.cipx", text, StringComparison.OrdinalIgnoreCase);
        var envelope = Assert.IsType<ResultEnvelope>(result.Data);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(envelope.Data));
        var lastError = document.RootElement.GetProperty("lastError").GetString();
        Assert.Contains("[路径已隐藏]", lastError);
        Assert.Contains("restartPending", text);
    }

    [Fact]
    public async Task Web白名单_允许三个插件命令()
    {
        foreach (var command in new[] { CommandNames.Plugin.Status, CommandNames.Plugin.Check, CommandNames.Plugin.Update })
        {
            Assert.True(LoopbackCommandCatalog.IsAllowed(command));
            var result = await _dispatcher.ExecuteWebAsync(Request(command));
            Assert.True(result.Ok);
        }
        Assert.Equal(1, _update.CheckCalls);
        Assert.Equal(0, _update.UpdateCalls);
    }

    [Fact]
    public async Task 更新服务缺失_返回IPC不可用且不伪装成功()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var paths = new PluginPaths(_root);
        var dispatcher = new CommandDispatcher(provider, paths, new FileStore(paths), new CommandAudit(paths),
            new HostIpcProbe(provider), NullLogger<CommandDispatcher>.Instance);

        var result = await dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Status));

        Assert.False(result.Ok);
        Assert.Equal(ExitCodes.IpcUnavailable, Assert.IsType<ResultEnvelope>(result.Data).ExitCode);
    }

    [Fact]
    public async Task 正式更新契约_阶段可读且检查版本不会被状态覆盖()
    {
        var service = new FormalPluginUpdateService();
        using var provider = new ServiceCollection().AddSingleton<Features.Update.IPluginUpdateService>(service).BuildServiceProvider();
        var paths = new PluginPaths(_root);
        var dispatcher = new CommandDispatcher(provider, paths, new FileStore(paths), new CommandAudit(paths),
            new HostIpcProbe(provider), NullLogger<CommandDispatcher>.Instance);

        var status = await dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Status));
        var checkedResult = await dispatcher.ExecuteAsync(Request(CommandNames.Plugin.Check));

        Assert.True(status.Ok, status.Message);
        Assert.True(checkedResult.Ok, checkedResult.Message);
        Assert.Contains("RestartPending", JsonSerializer.Serialize(status), StringComparison.Ordinal);
        Assert.Contains("1.0.0.21", JsonSerializer.Serialize(status), StringComparison.Ordinal);
        var checkJson = JsonSerializer.Serialize(checkedResult);
        Assert.True(checkJson.Contains("1.0.0.22", StringComparison.Ordinal), checkJson);
        Assert.Equal(1, service.CheckCalls);
    }

    private static CommandRequest Request(string command, bool apply = false, bool dryRun = true,
        IReadOnlyDictionary<string, string?>? args = null)
        => new(command, args ?? new Dictionary<string, string?>(), "tests", apply, dryRun);

    public void Dispose()
    {
        _provider.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private sealed class FormalPluginUpdateService : Features.Update.IPluginUpdateService
    {
        public int CheckCalls { get; private set; }
        public Features.Update.PluginUpdateStatus Status { get; } = new()
        {
            Stage = Features.Update.PluginUpdateStage.RestartPending,
            CurrentVersion = "1.0.0.21",
            LatestVersion = "1.0.0.21",
            LastError = "safe"
        };

        public Task<Features.Update.PluginUpdateCheckResult> CheckAsync(CancellationToken ct = default)
        {
            CheckCalls++;
            return Task.FromResult(new Features.Update.PluginUpdateCheckResult
            {
                Ok = true, UpdateAvailable = true, CurrentVersion = "1.0.0.21", LatestVersion = "1.0.0.22"
            });
        }

        public Task<Features.Update.PluginUpdateResult> UpdateAsync(bool apply, bool restartNow, CancellationToken ct = default)
            => throw new InvalidOperationException("not used");

        public Task<Features.Update.PluginUpdateResult> ApplyStagedAsync(bool restartNow, CancellationToken ct = default)
            => throw new InvalidOperationException("not used");
    }

    private sealed class FakePluginUpdateService : Features.Update.IPluginUpdateService
    {
        public Features.Update.PluginUpdateStatus Status { get; set; } = new()
        {
            CurrentVersion = "1.0.0.21", LatestVersion = "1.0.0.21", Stage = Features.Update.PluginUpdateStage.Idle
        };
        public Features.Update.PluginUpdateCheckResult CheckResult { get; set; } = new() { Ok = true, Message = "已是最新" };
        public int CheckCalls { get; private set; }
        public int UpdateCalls { get; private set; }
        public int ApplyCalls { get; private set; }
        public bool LastApply { get; private set; }
        public bool LastRestartNow { get; private set; }

        public Task<Features.Update.PluginUpdateCheckResult> CheckAsync(CancellationToken ct = default)
        {
            CheckCalls++;
            return Task.FromResult(CheckResult);
        }

        public Task<Features.Update.PluginUpdateResult> UpdateAsync(bool apply, bool restartNow, CancellationToken ct = default)
        {
            UpdateCalls++;
            LastApply = apply;
            LastRestartNow = restartNow;
            Status = new Features.Update.PluginUpdateStatus
            {
                CurrentVersion = "1.0.0.22", LatestVersion = "1.0.0.22", Stage = Features.Update.PluginUpdateStage.Staged
            };
            return Task.FromResult(new Features.Update.PluginUpdateResult
            {
                Ok = true, Stage = Features.Update.PluginUpdateStage.Staged, Message = "更新已暂存"
            });
        }

        public Task<Features.Update.PluginUpdateResult> ApplyStagedAsync(bool restartNow, CancellationToken ct = default)
        {
            ApplyCalls++;
            LastRestartNow = restartNow;
            return Task.FromResult(new Features.Update.PluginUpdateResult
            {
                Ok = true, Stage = Features.Update.PluginUpdateStage.RestartPending, Message = "已请求重启"
            });
        }
    }
}
