using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Bridge;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClassExland.Tests;

public sealed class AdvancedControlCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cx-advanced-" + Guid.NewGuid().ToString("N"));
    private readonly IPluginPaths _paths;
    private readonly ServiceProvider _provider;
    private readonly CommandDispatcher _dispatcher;

    public AdvancedControlCommandTests()
    {
        _paths = new PluginPaths(_root);
        var services = new ServiceCollection();
        services.AddSingleton(_paths);
        services.AddSingleton(new RemoteConfigStore(_paths));
        _provider = services.BuildServiceProvider();
        _dispatcher = new CommandDispatcher(_provider, _paths, new FileStore(_paths), new CommandAudit(_paths),
            new HostIpcProbe(_provider), NullLogger<CommandDispatcher>.Instance);
    }

    [Fact]
    public void 高级控制配置默认关闭且关闭时不放行()
    {
        Assert.False(new RemoteConfig().EnableAdvancedControl);
        Assert.False(RemoteConfig.Sanitize(new RemoteConfig()).EnableAdvancedControl);
        Assert.True(RemoteConfig.Sanitize(new RemoteConfig { EnableAdvancedControl = true }).EnableAdvancedControl);
        Assert.True(CommandNames.IsAdvanced("advanced.exec"));
        Assert.Contains(CommandNames.Advanced.Exec, CommandNames.WriteCommands);
        Assert.Contains(CommandNames.Advanced.Exec, CommandNames.DangerousCommands);
    }

    [Fact]
    public async Task 高级控制未开启时拒绝执行脚本()
    {
        WriteRemoteConfig(advanced: false);
        var result = await _dispatcher.ExecuteAsync(new CommandRequest(
            CommandNames.Advanced.Exec,
            new Dictionary<string, string?>
            {
                ["script"] = "Write-Output 'should-not-run'",
                ["confirm"] = "yes",
                ["elevate"] = "never"
            },
            "tests", Apply: true, DryRun: false));

        Assert.False(result.Ok);
        Assert.Contains("高级控制未启用", result.Message);
    }

    [Fact]
    public async Task 高级控制预览不执行且需要确认()
    {
        WriteRemoteConfig(advanced: true);

        var preview = await _dispatcher.ExecuteAsync(new CommandRequest(
            CommandNames.Advanced.Exec,
            new Dictionary<string, string?> { ["script"] = "Write-Output 'preview'", ["elevate"] = "never" },
            "tests", Apply: false, DryRun: true));
        var noConfirm = await _dispatcher.ExecuteAsync(new CommandRequest(
            CommandNames.Advanced.Exec,
            new Dictionary<string, string?> { ["script"] = "Write-Output 'no-confirm'", ["elevate"] = "never" },
            "tests", Apply: true, DryRun: false));

        Assert.True(preview.Ok);
        Assert.False(noConfirm.Ok);
        Assert.Contains("--confirm yes", noConfirm.Message);
    }

    [Fact]
    public async Task 高级控制执行脚本_非提权()
    {
        if (!OperatingSystem.IsWindows()) return;
        WriteRemoteConfig(advanced: true);

        var result = await _dispatcher.ExecuteAsync(new CommandRequest(
            CommandNames.Advanced.Exec,
            new Dictionary<string, string?>
            {
                ["script"] = "Write-Output 'hello-advanced'",
                ["confirm"] = "yes",
                ["elevate"] = "never",
                ["timeout"] = "30"
            },
            "tests", Apply: true, DryRun: false));

        Assert.True(result.Ok, result.Message + " | " + JsonSerializer.Serialize(result.Data));
        Assert.Contains("hello-advanced", JsonSerializer.Serialize(result.Data));
    }

    [Fact]
    public async Task 高级控制脚本缺失时校验失败()
    {
        WriteRemoteConfig(advanced: true);
        var result = await _dispatcher.ExecuteAsync(new CommandRequest(
            CommandNames.Advanced.Exec,
            new Dictionary<string, string?> { ["confirm"] = "yes" },
            "tests", Apply: true, DryRun: false));

        Assert.False(result.Ok);
        Assert.Contains("script", result.Message);
    }

    private void WriteRemoteConfig(bool advanced)
    {
        var cfg = new RemoteConfig
        {
            Enabled = true,
            ServerUrl = "https://unit.example",
            BearerToken = "unit-token",
            EnableAdvancedControl = advanced
        };
        File.WriteAllText(_paths.Get(ConfigFiles.Remote), JsonSerializer.Serialize(cfg));
    }

    public void Dispose()
    {
        _provider.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
