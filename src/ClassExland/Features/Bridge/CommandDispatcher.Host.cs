using System.Diagnostics;
using ClassExland.Contracts;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Bridge;

/// <summary>
/// 宿主级动作：远程重启与配置热重载。
/// 两者都由管理员从远程站显式下发；重启属于高危命令，必须带 confirm=yes。
/// </summary>
public sealed partial class CommandDispatcher
{
    /// <summary>
    /// app.restart：延迟启动一个新的宿主进程，然后让当前进程优雅退出。
    /// 先返回结果、由后台任务在 3 秒后再停宿主，确保远程指令的 ack 能发出去。
    /// </summary>
    private Task<CommandResult> WriteAppRestartAsync(CommandRequest r, CancellationToken ct)
    {
        var delay = Math.Clamp(GetArgInt(r, "delay", 5), 3, 300);
        if (!r.Apply)
            return Task.FromResult(Preview(
                new { action = "app restart", delaySeconds = delay },
                $"预览：将在 {delay} 秒后重启 ClassIsland（需 --yes --confirm yes 执行）"));

        if (!OperatingSystem.IsWindows())
            return Task.FromResult(Fail(ExitCodes.Validation, "远程重启目前只支持 Windows 宿主。"));

        var executable = ResolveHostExecutable();
        if (executable is null)
            return Task.FromResult(Fail(ExitCodes.IpcUnavailable, "找不到 ClassIsland 可执行文件，未重启。"));

        try
        {
            // cmd 的 timeout 等待 delay 秒后再 start，给当前进程留出退出和 ack 的时间。
            var commandLine = $"/c timeout /t {delay} /nobreak >nul & start \"\" \"{executable}\"";
            var psi = new ProcessStartInfo("cmd.exe", commandLine)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory
            };
            var helper = Process.Start(psi);
            if (helper is null)
                return Task.FromResult(Fail(ExitCodes.IpcUnavailable, "无法启动重启辅助进程，未重启。"));
            try { helper.Dispose(); } catch { /* 已分离 */ }

            _ = Task.Run(async () =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch { }
                RequestHostExit();
            });

            return Task.FromResult(Ok(
                new { restart = true, delaySeconds = delay, executable },
                $"已安排 {delay} 秒后重启 ClassIsland；远程结果会先回报。"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Fail(ExitCodes.Validation, $"安排重启失败：{ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>remote.reload：不重启进程，重新读磁盘配置并热重载预备铃/布局/宿主核心设置。</summary>
    private async Task<CommandResult> WriteRemoteReloadAsync(CommandRequest r, CancellationToken ct)
    {
        if (!r.Apply)
            return Preview(new { action = "remote reload" },
                "预览：重新加载预备铃、布局与宿主核心配置（需 --yes 执行）");

        var svc = TryResolveInterface("ClassExland.Features.Remote.IRemoteSyncService");
        var result = await TryInvokeAsync(svc, "ReloadRuntimeAsync", Array.Empty<object?>(), ct).ConfigureAwait(false);
        if (result is null)
            return Fail(ExitCodes.IpcUnavailable, "远程同步服务不可用（RemoteModule 未提供 ReloadRuntimeAsync）");

        var detail = TryParseJsonSummary(result);
        var ok = ReadBoolKey(detail, "ok") ?? true;
        var message = ReadStringKey(detail, "message") ?? (ok ? "配置已重载" : "配置重载失败");
        return ok
            ? Ok(new { reloaded = true, detail }, message)
            : Fail(ExitCodes.Validation, message, detail);
    }

    private static string? ResolveHostExecutable()
    {
        var fallback = Path.Combine(AppContext.BaseDirectory, "ClassIsland.exe");
        if (File.Exists(fallback)) return fallback;

        var path = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) &&
            !string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            return path;
        return File.Exists(path ?? "") ? path : null;
    }

    private void RequestHostExit()
    {
        var lifetime = TryService<IHostApplicationLifetime>();
        if (lifetime is not null)
        {
            try { lifetime.StopApplication(); } catch { /* 下面兜底 */ }
            // StopApplication 只是发出请求；若宿主没有在 8 秒内退出，强制结束避免出现双实例。
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(8)).ConfigureAwait(false); } catch { }
                Environment.Exit(0);
            });
            return;
        }
        Environment.Exit(0);
    }
}
