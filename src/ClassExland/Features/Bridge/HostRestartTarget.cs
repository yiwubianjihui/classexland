namespace ClassExland.Features.Bridge;

/// <summary>
/// 宿主重启目标。区分两种真实部署形态：
/// ① 直接跑 <c>ClassIsland.exe</c>；② 跑 <c>dotnet ClassIsland.dll</c>（脚本/服务方式启动）。
///
/// 旧实现把 <c>Environment.ProcessPath</c> 当成宿主程序，形态②下它等于 dotnet.exe，
/// <c>start "" dotnet.exe</c> 只会打开一个不带任何参数的 dotnet CLI 并立刻退出，
/// 而当前进程已经按命令退出——教室机上表现为「重启指令执行后屏幕黑掉，直到有人手动开机」。
/// 解析不出来时返回 null，调用方必须拒绝重启而不是硬来。
/// </summary>
public readonly record struct HostRestartTarget(string FileName, string Arguments, string WorkingDirectory)
{
    public static HostRestartTarget? Resolve(
        string? processPath,
        string baseDirectory,
        string[]? commandLineArgs,
        Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var args = commandLineArgs ?? Array.Empty<string>();

        // ① 同目录自带 exe：最稳，参数一律交给宿主自己的默认逻辑。
        var ownExe = Path.Combine(baseDirectory, "ClassIsland.exe");
        if (fileExists(ownExe)) return new HostRestartTarget(ownExe, "", baseDirectory);

        // ② dotnet + dll：复用同一个 dotnet 与同一个 dll，并带上原始后续参数。
        if (IsDotnet(processPath))
        {
            var dll = args.Length > 1 && args[1].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                      && fileExists(args[1])
                ? Path.GetFullPath(args[1])
                : null;
            if (dll is null) return null;
            var rest = string.Join(" ", args.Skip(2)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
            return new HostRestartTarget(processPath!, rest.Length == 0 ? $"\"{dll}\"" : $"\"{dll}\" {rest}",
                Path.GetDirectoryName(dll) ?? baseDirectory);
        }

        // ③ 其它情况：进程路径本身就是宿主可执行文件才敢重启。
        if (!string.IsNullOrWhiteSpace(processPath) && fileExists(processPath))
            return new HostRestartTarget(processPath, "",
                Path.GetDirectoryName(Path.GetFullPath(processPath)) ?? baseDirectory);

        return null;
    }

    private static bool IsDotnet(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Equals("dotnet", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>拼 cmd.exe 的 <c>start</c> 参数；文件名整体加引号，参数原样跟在后面。</summary>
    public string BuildStartCommand(int delaySeconds)
        => $"/c timeout /t {delaySeconds} /nobreak >nul & start \"\" \"{FileName}\"{(!string.IsNullOrWhiteSpace(Arguments) ? " " + Arguments : "")}";
}
