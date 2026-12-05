using ClassExland.Features.Update;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClassExland.Updater;

public interface IHostRestartProbe
{
    bool WaitHealthy(Process process);
}

public sealed class HostRestartProbe : IHostRestartProbe
{
    public bool WaitHealthy(Process process) => !process.WaitForExit(TimeSpan.FromSeconds(10));
}

public sealed class UpdateDirectorySwitcher
{
    private readonly Action<string, string> _move;
    private readonly Action<int> _waitForExit;
    private readonly Func<UpdaterRequest, Process> _restart;
    private readonly IHostRestartProbe _restartProbe;
    private readonly TimeProvider _timeProvider;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    public UpdateDirectorySwitcher(Action<string, string>? move = null, Action<int>? waitForExit = null,
        Func<UpdaterRequest, Process>? restart = null, TimeProvider? timeProvider = null, IHostRestartProbe? restartProbe = null)
    {
        _move = move ?? Directory.Move;
        _waitForExit = waitForExit ?? WaitForExit;
        _restart = restart ?? StartHost;
        _restartProbe = restartProbe ?? new HostRestartProbe();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public UpdaterResult Execute(UpdaterRequest request)
    {
        var store = new PluginUpdateStateStore(request.StatePath);
        var state = store.Load();
        try
        {
            Validate(request);
            var staged = StagedUpdate.Load(request.StagingDirectory);
            if (staged.Version != request.Version || !staged.Sha256.Equals(request.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("暂存版本/哈希与更新请求不一致。");
            staged.Verify(request.StagingDirectory);
            state.Stage = PluginUpdateStage.Applying;
            state.LatestVersion = request.Version;
            state.Sha256 = request.Sha256;
            state.LastError = null;
            state.NotificationPending = false;
            store.Save(state);

            _waitForExit(request.HostProcessId);
            EnsureDeadline(request);
            Directory.CreateDirectory(request.BackupDirectory);
            var backup = Path.Combine(request.BackupDirectory,
                $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}".Replace("-", ""));
            var hadPrevious = Directory.Exists(request.PluginDirectory);
            if (hadPrevious) _move(request.PluginDirectory, backup);
            try
            {
                EnsureDeadline(request);
                _move(request.StagingDirectory, request.PluginDirectory);
            }
            catch
            {
                if (hadPrevious && !Directory.Exists(request.PluginDirectory)) _move(backup, request.PluginDirectory);
                throw;
            }

            state.Stage = PluginUpdateStage.Succeeded;
            state.NotificationPending = true;
            state.BackupPathDigest = UpdateProtocol.HashPath(backup);
            store.Save(state);
            try
            {
                EnsureDeadline(request);
                var process = _restart(request);
                if (!_restartProbe.WaitHealthy(process)) throw new InvalidOperationException("宿主启动后立即退出。");
                PruneBackups(request.BackupDirectory);
                return new UpdaterResult(true, "更新成功，宿主已启动。", backup);
            }
            catch
            {
                // 新目录切换成功但宿主启动失败，必须恢复旧插件。
                if (Directory.Exists(request.PluginDirectory))
                    Directory.Delete(request.PluginDirectory, true);
                if (hadPrevious)
                {
                    _move(backup, request.PluginDirectory);
                    var previous = _restart(request);
                    _restartProbe.WaitHealthy(previous);
                }
                throw;
            }
        }
        catch (Exception ex)
        {
            state.Stage = PluginUpdateStage.Failed;
            state.LastError = ex.Message;
            state.NotificationPending = false;
            try { store.Save(state); } catch { }
            return new UpdaterResult(false, ex.Message, null);
        }
    }

    public static void Validate(UpdaterRequest request)
    {
        if (request.HostProcessId <= 0) throw new ArgumentException("宿主 PID 无效。");
        if (string.IsNullOrWhiteSpace(request.HostExecutable) || !File.Exists(request.HostExecutable))
            throw new InvalidDataException("宿主可执行文件不存在。");
        if (!Path.IsPathFullyQualified(request.PluginDirectory) || !Path.IsPathFullyQualified(request.StagingDirectory)
            || !Path.IsPathFullyQualified(request.BackupDirectory) || string.IsNullOrWhiteSpace(request.StatePath))
            throw new InvalidDataException("更新请求路径必须为绝对路径。");
        var plugin = Path.GetFullPath(request.PluginDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var staging = Path.GetFullPath(request.StagingDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var backup = Path.GetFullPath(request.BackupDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (plugin.StartsWith(staging, StringComparison.OrdinalIgnoreCase)
            || staging.StartsWith(plugin, StringComparison.OrdinalIgnoreCase)
            || backup.StartsWith(plugin, StringComparison.OrdinalIgnoreCase)
            || plugin.StartsWith(backup, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装、暂存和备份目录不能重叠。");
        if (!string.Equals(Path.GetPathRoot(plugin), Path.GetPathRoot(staging), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetPathRoot(plugin), Path.GetPathRoot(backup), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装、暂存和备份目录必须在同一卷。");
        if (request.SwitchDeadline <= DateTimeOffset.UtcNow) throw new OperationCanceledException("安全窗口已关闭，取消更新。");
    }

    private static void PruneBackups(string backupRoot)
    {
        try
        {
            foreach (var old in Directory.EnumerateDirectories(backupRoot)
                .OrderByDescending(path => Directory.GetLastWriteTimeUtc(path)).Skip(3))
                Directory.Delete(old, true);
        }
        catch { /* 清理历史备份不能影响已经成功的更新。 */ }
    }

    private void EnsureDeadline(UpdaterRequest request)
    {
        if (request.SwitchDeadline is { } deadline && _timeProvider.GetUtcNow() >= deadline)
            throw new OperationCanceledException("安全窗口已关闭，取消更新。");
    }

    private static void WaitForExit(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.WaitForExit((int)TimeSpan.FromMinutes(5).TotalMilliseconds))
                throw new TimeoutException("等待宿主正常退出超时；未执行强杀，也未切换目录。");
            // Process.GetProcessById 拿到的对象没有启动进程，直接读 ExitCode 会抛
            // "Process was not started by this object"，导致更新在切换目录前被误判失败。
            if (!GetExitCodeProcess(process.Handle, out var exitCode))
                throw new InvalidOperationException("无法读取宿主退出码，取消更新。");
            if (exitCode != 0) throw new InvalidOperationException($"宿主退出码为 {exitCode}，取消更新。");
        }
        catch (ArgumentException)
        {
            // 宿主在更新器接管前就已退出并释放 PID：视为已正常退出。
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("exited", StringComparison.OrdinalIgnoreCase))
        {
            // 同上：竞态导致进程对象失效，不阻塞目录切换。
        }
    }

    private static Process StartHost(UpdaterRequest request)
    {
        var info = new ProcessStartInfo
        {
            FileName = request.HostUsesDotnet ? FindDotnet() : request.HostExecutable,
            UseShellExecute = false,
            WorkingDirectory = string.IsNullOrWhiteSpace(request.HostWorkingDirectory)
                ? Path.GetDirectoryName(request.HostExecutable)! : request.HostWorkingDirectory
        };
        if (request.HostUsesDotnet) info.ArgumentList.Add(request.HostExecutable);
        foreach (var argument in request.HostArguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException("宿主重启失败。");
    }

    public static string FindDotnet()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        foreach (var path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(path, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            if (File.Exists(candidate)) return candidate;
        }
        throw new InvalidOperationException("找不到 dotnet 宿主。");
    }
}

public sealed record UpdaterResult(bool Success, string Message, string? BackupPath);
