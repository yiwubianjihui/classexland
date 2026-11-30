using System.Diagnostics;
using System.Reflection;
using ClassIsland.Core.Abstractions.Services;
using ClassExland.Contracts;
using ClassExland.Features.Bell;
using ClassExland.Features.Update;
using ClassExland.Infra;
using ClassExland.Updater;
using Microsoft.Extensions.DependencyInjection;

namespace ClassExland.Features.Update;

public sealed record PluginUpdateInstallation(string PluginDirectory, string CurrentVersion, string PluginId,
    string ApiVersion, string EntranceAssembly);

public interface IPluginUpdateEnvironment : IUpdateSchedule
{
    PluginUpdateInstallation GetInstallation();
    string GetStatePath();
    string GetStagingDirectory();
    string GetBackupDirectory();
    string GetUpdaterRuntimeDirectory();
    string GetHostExecutable();
    bool HostUsesDotnet { get; }
    IReadOnlyList<string> GetHostArguments();
    string GetHostWorkingDirectory();
    int HostProcessId { get; }
    void StopHost();
}

public interface IPluginUpdateTransport
{
    Task<HttpResponseMessage> SendAsync(Func<string, HttpRequestMessage> requestFactory, CancellationToken ct);
}

public interface IPluginUpdateProcessLauncher
{
    int Start(UpdaterRequest request, string runtimeDirectory);
}

public interface IPluginUpdateNotifications
{
    Task NotifySucceededAsync(string version, CancellationToken ct);
}

public interface IPluginUpdateClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemPluginUpdateClock : IPluginUpdateClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>默认宿主环境：安装目录优先使用宿主已加载插件信息，绝不以配置目录代替。</summary>
public sealed class HostPluginUpdateEnvironment : IPluginUpdateEnvironment
{
    private readonly IServiceProvider _services;
    private readonly IPluginPaths _paths;
    private readonly Assembly _entryAssembly;
    private readonly IPluginUpdateClock _clock;

    public HostPluginUpdateEnvironment(IServiceProvider services, IPluginPaths paths, Assembly? entryAssembly = null,
        IPluginUpdateClock? clock = null)
    {
        _services = services;
        _paths = paths;
        _entryAssembly = entryAssembly ?? typeof(PluginUpdateService).Assembly;
        _clock = clock ?? new SystemPluginUpdateClock();
    }

    public PluginUpdateInstallation GetInstallation()
    {
        var version = _entryAssembly.GetName().Version?.ToString() ?? "0.0.0.0";
        _ = _services.GetService<IPluginService>();
        var loaded = IPluginService.LoadedPlugins?.FirstOrDefault(info =>
            string.Equals(Path.GetFileNameWithoutExtension(info.Manifest?.EntranceAssembly ?? ""),
                _entryAssembly.GetName().Name, StringComparison.OrdinalIgnoreCase));
        var folder = loaded?.PluginFolderPath;
        if (!string.IsNullOrWhiteSpace(folder)) folder = Path.GetFullPath(folder);
        var location = _entryAssembly.Location;
        if (string.IsNullOrWhiteSpace(folder) && !string.IsNullOrWhiteSpace(location)) folder = Path.GetDirectoryName(location);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) throw new InvalidOperationException("无法确定插件安装目录。");
        return new PluginUpdateInstallation(folder!, version, loaded?.Manifest?.Id ?? UpdateProtocol.DefaultPluginId,
            loaded?.Manifest?.ApiVersion ?? UpdateProtocol.ExpectedApiVersion, loaded?.Manifest?.EntranceAssembly ?? "ClassExland.dll");
    }

    public UpdateScheduleSnapshot Snapshot()
    {
        var timeline = _services.GetService<IBellTimeline>();
        var next = timeline?.NextPrepareBell?.At;
        return new UpdateScheduleSnapshot(Map(timeline?.VirtualState ?? VirtualTimeState.None), _clock.UtcNow, next);
    }

    public string GetStatePath() => _paths.Get("plugin-update-state.json");
    public string GetStagingDirectory() => SameVolumeDirectory(GetInstallation().PluginDirectory, ".class-exland-staging", "yibianhui.classexland");
    public string GetBackupDirectory() => SameVolumeDirectory(GetInstallation().PluginDirectory, ".class-exland-backups", "plugin-update");
    public string GetUpdaterRuntimeDirectory() => Path.Combine(Path.GetTempPath(), "ClassExland.Updater", Guid.NewGuid().ToString("N"));

    private static string SameVolumeDirectory(string pluginDirectory, string root, string leaf)
        => Path.Combine(Path.GetDirectoryName(pluginDirectory.TrimEnd(Path.DirectorySeparatorChar))!, root, leaf);

    public string GetHostExecutable()
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("无法获取宿主进程路径。");
        if (Path.GetFileName(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(path).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var arguments = Environment.GetCommandLineArgs();
            if (arguments.Length > 1 && File.Exists(arguments[1])) path = Path.GetFullPath(arguments[1]);
        }
        return Path.GetFullPath(path);
    }

    public bool HostUsesDotnet => Path.GetExtension(GetHostExecutable()).Equals(".dll", StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<string> GetHostArguments() => Environment.GetCommandLineArgs().Skip(HostUsesDotnet ? 2 : 1).ToArray();
    public string GetHostWorkingDirectory() => Path.GetDirectoryName(GetHostExecutable()) ?? Environment.CurrentDirectory;
    public int HostProcessId => Environment.ProcessId;

    public void StopHost()
    {
        // 通过反射避免更新器项目/插件代码强依赖宿主 AppBase 的具体生命周期。
        var type = Type.GetType("ClassIsland.Core.AppBase, ClassIsland.Core")
            ?? AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "ClassIsland.Core")
                ?.GetType("ClassIsland.Core.AppBase")
            ?? throw new InvalidOperationException("无法解析宿主 AppBase。");
        var current = type.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? throw new InvalidOperationException("AppBase.Current 不可用。");
        var stop = current.GetType().GetMethod("Stop", Type.EmptyTypes)
            ?? throw new MissingMethodException("AppBase.Stop() 不可用。");
        stop.Invoke(current, null);
    }

    private static UpdateTimeState Map(VirtualTimeState state) => state switch
    {
        VirtualTimeState.PrepareOnClass => UpdateTimeState.PrepareOnClass,
        VirtualTimeState.OnClass => UpdateTimeState.OnClass,
        VirtualTimeState.Breaking => UpdateTimeState.Breaking,
        VirtualTimeState.AfterSchool => UpdateTimeState.AfterSchool,
        _ => UpdateTimeState.None
    };
}

public sealed class RemoteUpdateHttpAdapter : IPluginUpdateTransport
{
    private readonly Func<Remote.RemoteConfig> _configProvider;

    public RemoteUpdateHttpAdapter(Func<Remote.RemoteConfig> configProvider) => _configProvider = configProvider;

    public async Task<HttpResponseMessage> SendAsync(Func<string, HttpRequestMessage> requestFactory, CancellationToken ct)
    {
        // RemoteHttpClient 是 Remote 模块的 internal 类型；为保持模块边界，通过反射复用其
        // 证书策略、备用地址故障转移与超时行为，而不复制一套网络实现。
        var type = typeof(Remote.RemoteConfig).Assembly.GetType("ClassExland.Features.Remote.RemoteHttpClient", true)!;
        var client = Activator.CreateInstance(type, _configProvider())!;
        try
        {
            var method = type.GetMethod("SendAsync", new[] { typeof(Func<string, HttpRequestMessage>), typeof(CancellationToken), typeof(bool) })
                ?? throw new MissingMethodException("RemoteHttpClient.SendAsync");
            return await (Task<HttpResponseMessage>)method.Invoke(client, new object[] { requestFactory, ct, true })!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
        finally { (client as IDisposable)?.Dispose(); }
    }
}

public sealed class PluginUpdateProcessLauncher : IPluginUpdateProcessLauncher
{
    public int Start(UpdaterRequest request, string runtimeDirectory)
    {
        Directory.CreateDirectory(runtimeDirectory);
        var requestPath = Path.Combine(runtimeDirectory, "request.json");
        File.WriteAllText(requestPath, System.Text.Json.JsonSerializer.Serialize(request));
        var info = new ProcessStartInfo
        {
            FileName = UpdateDirectorySwitcher.FindDotnet(),
            UseShellExecute = false,
            WorkingDirectory = runtimeDirectory,
            CreateNoWindow = true
        };
        info.ArgumentList.Add(Path.Combine(runtimeDirectory, "ClassExland.Updater.dll"));
        info.ArgumentList.Add("--request");
        info.ArgumentList.Add(requestPath);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动外部更新器。");
        return process.Id;
    }
}
