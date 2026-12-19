using System.Diagnostics;
using System.Security.Principal;
using System.Text;

namespace ClassExland.Features.Bridge;

/// <summary>
/// 高级控制的脚本执行器（仅 Windows）：把一段 PowerShell 脚本写到独立文件后执行，
/// 可选通过 UAC 请求管理员权限（Start-Process -Verb RunAs）。
/// 脚本标准输出/错误与退出码都落在临时目录文件中，父进程只负责等待与读取，
/// 避免提权后的子进程输出无法跨 UAC 边界回传的问题。
/// </summary>
public static class AdvancedScriptRunner
{
    public sealed record Result(
        bool Ok, int ExitCode, bool Elevated, bool TimedOut, bool Canceled,
        string StdOut, string StdErr, string Message);

    private const int MaxStreamChars = 8000;

    /// <summary>当前进程是否已具备管理员令牌。</summary>
    public static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 执行 PowerShell 脚本。
    /// <paramref name="elevateMode"/>：never（不请求提权）/ auto（当前非管理员时请求 UAC）/ always。
    /// </summary>
    public static async Task<Result> RunAsync(
        string script, string elevateMode, int timeoutSeconds, string? workingDirectory, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return new Result(false, -1, false, false, false, "", "", "高级控制目前只支持 Windows 教室机。");

        var mode = (elevateMode ?? "never").Trim().ToLowerInvariant();
        if (mode is not ("never" or "auto" or "always")) mode = "never";
        var alreadyAdmin = IsProcessElevated();
        var needElevate = mode == "always" || (mode == "auto" && !alreadyAdmin);
        var elevated = needElevate && !alreadyAdmin;
        var timeout = Math.Clamp(timeoutSeconds <= 0 ? 60 : timeoutSeconds, 1, 600);

        var workDir = CreateWorkDirectory();
        if (workDir is null)
            return new Result(false, -1, elevated, false, false, "", "", "无法创建临时目录。");

        try
        {
            var payloadPath = Path.Combine(workDir, "payload.ps1");
            var launcherPath = Path.Combine(workDir, "launcher.ps1");
            var elevatePath = Path.Combine(workDir, "elevate.ps1");
            var outPath = Path.Combine(workDir, "stdout.txt");
            var errPath = Path.Combine(workDir, "stderr.txt");
            var codePath = Path.Combine(workDir, "code.txt");

            // Windows PowerShell 5.1 按 BOM 判断 UTF-8，脚本里含中文时必须带 BOM。
            File.WriteAllText(payloadPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.WriteAllText(launcherPath, LauncherScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.WriteAllText(elevatePath, ElevateScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var launcherArgs = new List<string>
            {
                "-Payload", payloadPath, "-Out", outPath, "-Err", errPath, "-Code", codePath,
                "-WorkDir", workingDirectory ?? "", "-TimeoutSeconds", timeout.ToString()
            };

            if (!elevated)
            {
                var (exitCode, timedOut, canceled, launchErr) = await RunProcessAsync(
                    "powershell.exe",
                    BuildArgs(launcherPath, launcherArgs),
                    timeout + 30,
                    ct).ConfigureAwait(false);
                if (canceled)
                    return new Result(false, -1, false, false, true, "", launchErr, "脚本执行被取消。");
                if (!File.Exists(codePath))
                {
                    if (timedOut)
                        return new Result(false, 124, false, true, false, ReadIfExists(outPath), ReadIfExists(errPath),
                            $"脚本执行超时（{timeout} 秒），已终止。");
                    return new Result(false, exitCode, false, false, false, ReadIfExists(outPath), ReadIfExists(errPath),
                        "脚本启动失败：" + (string.IsNullOrWhiteSpace(launchErr) ? "没有产生退出码" : launchErr));
                }
                return BuildResult(elevated: false, timedOut: false, canceled: false, codePath, outPath, errPath);
            }

            // 提权路径：launch.ps1 只负责 Start-Process -Verb RunAs 启动提权后的 launcher；
            // 之后父进程轮询 code.txt 等待结果（UAC 弹窗等待时间不计入 timeout，但整体有上限）。
            var elevateArgs = new List<string>
            {
                "-Launcher", launcherPath, "-Payload", payloadPath, "-Out", outPath, "-Err", errPath,
                "-Code", codePath, "-WorkDir", workingDirectory ?? "", "-TimeoutSeconds", timeout.ToString()
            };
            using var elevateProc = StartHiddenProcess("powershell.exe", BuildArgs(elevatePath, elevateArgs));
            if (elevateProc is null)
                return new Result(false, -1, true, false, false, "", "", "无法启动管理员授权进程。");

            var launcherExit = DateTime.MinValue;
            var deadline = DateTime.UtcNow.AddSeconds(timeout + 90);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(codePath)) break;
                if (elevateProc.HasExited)
                {
                    if (launcherExit == DateTime.MinValue) launcherExit = DateTime.UtcNow;
                    if (DateTime.UtcNow - launcherExit > TimeSpan.FromSeconds(1.5)) break;
                }
                try { await Task.Delay(200, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
            }

            if (!File.Exists(codePath))
            {
                var stderr = "";
                try { if (elevateProc.WaitForExit(500)) stderr = elevateProc.StandardError.ReadToEnd(); } catch { }
                var expired = DateTime.UtcNow >= deadline;
                return new Result(false, expired ? 124 : -1, true, expired, !expired,
                    ReadIfExists(outPath), ReadIfExists(errPath),
                    expired
                        ? $"等待管理员授权或脚本执行超时（{timeout} 秒）。"
                        : "未获得管理员权限：UAC 被取消或提权进程启动失败"
                          + (string.IsNullOrWhiteSpace(stderr) ? "。" : "（" + Truncate(stderr, 300) + "）"));
            }
            return BuildResult(elevated: true, timedOut: false, canceled: false, codePath, outPath, errPath);
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private static Result BuildResult(bool elevated, bool timedOut, bool canceled, string codePath, string outPath, string errPath)
    {
        var codeText = ReadIfExists(codePath).Trim();
        var exitCode = int.TryParse(codeText, out var n) ? n : 1;
        var stdout = Truncate(ReadIfExists(outPath), MaxStreamChars);
        var stderr = Truncate(ReadIfExists(errPath), MaxStreamChars);
        if (exitCode == 124)
        {
            return new Result(false, 124, elevated, true, canceled, stdout, stderr, "脚本执行超时（已由启动器终止）。");
        }
        var ok = exitCode == 0;
        var message = ok ? "脚本已执行，退出码 0。" : $"脚本执行完成，退出码 {exitCode}。";
        return new Result(ok, exitCode, elevated, timedOut, canceled, stdout, stderr, message);
    }

    private static string[] BuildArgs(string scriptPath, IReadOnlyList<string> extra)
    {
        var args = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath };
        args.AddRange(extra);
        return args.ToArray();
    }

    private static async Task<(int ExitCode, bool TimedOut, bool Canceled, string StdErr)> RunProcessAsync(
        string fileName, string[] args, int timeoutSeconds, CancellationToken ct)
    {
        using var proc = StartHiddenProcess(fileName, args);
        if (proc is null) return (-1, false, false, "无法启动进程");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var err = "";
            try { err = await proc.StandardError.ReadToEndAsync().ConfigureAwait(false); } catch { }
            return (proc.ExitCode, false, false, err);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return (-1, !ct.IsCancellationRequested, ct.IsCancellationRequested, "");
        }
    }

    private static Process? StartHiddenProcess(string fileName, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            return Process.Start(psi);
        }
        catch
        {
            return null;
        }
    }

    private static string? CreateWorkDirectory()
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClassExland", "advanced"),
            Path.Combine(Path.GetTempPath(), "ClassExlandAdvanced")
        };
        foreach (var root in roots)
        {
            try
            {
                var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch
            {
                // 尝试下一个可写根目录
            }
        }
        return null;
    }

    private static string ReadIfExists(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) return "";
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return "";
        }
    }

    private static string Truncate(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "\n…（已截断）";

    private const string LauncherScript = """
param([string]$Payload,[string]$Out,[string]$Err,[string]$Code,[string]$WorkDir,[int]$TimeoutSeconds)
$ErrorActionPreference = 'Continue'
$exitCode = 1
try {
    if ($WorkDir -ne '' -and (Test-Path -LiteralPath $WorkDir)) { Set-Location -LiteralPath $WorkDir }
    $quoted = '"' + $Payload + '"'
    $p = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$quoted) -PassThru -WindowStyle Hidden -RedirectStandardOutput $Out -RedirectStandardError $Err
    # 先取 Handle：否则部分 Windows PowerShell 版本里 ExitCode 会保持 $null。
    $null = $p.Handle
    if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
        try { $p.Kill() } catch {}
        $exitCode = 124
    } else {
        $exitCode = $p.ExitCode
    }
} catch {
    try { [IO.File]::WriteAllText($Err, ($_ | Out-String), (New-Object System.Text.UTF8Encoding($false))) } catch {}
    $exitCode = 1
}
try { [IO.File]::WriteAllText($Code, [string]$exitCode, (New-Object System.Text.UTF8Encoding($false))) } catch {}
""";

    private const string ElevateScript = """
param([string]$Launcher,[string]$Payload,[string]$Out,[string]$Err,[string]$Code,[string]$WorkDir,[int]$TimeoutSeconds)
$q = {
    param([string]$v)
    return '"' + ($v -replace '"', '\"') + '"'
}
$argList = @(
    '-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass',
    '-File', (& $q $Launcher),
    '-Payload', (& $q $Payload),
    '-Out', (& $q $Out),
    '-Err', (& $q $Err),
    '-Code', (& $q $Code),
    '-WorkDir', (& $q $WorkDir),
    '-TimeoutSeconds', [string]$TimeoutSeconds
)
Start-Process -FilePath 'powershell.exe' -Verb RunAs -WindowStyle Hidden -ArgumentList $argList
""";
}
