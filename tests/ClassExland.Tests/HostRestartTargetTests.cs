using ClassExland.Features.Bridge;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// app.restart 的宿主启动方式解析（Task E3）。核心红线：绝不能把裸 dotnet.exe 当成宿主启动出去，
/// 那样当前进程退出后不会有新进程接管，教室白板直接黑屏。
/// </summary>
public class HostRestartTargetTests
{
    private const string Dotnet = @"C:\Program Files\dotnet\dotnet.exe";
    private const string BaseDirectory = @"C:\ClassIsland";
    private const string HostDll = @"C:\ClassIsland\ClassIsland.dll";

    private static bool OnlyDll(string path) =>
        path.Equals(HostDll, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void 同目录有宿主exe时优先用exe()
    {
        var target = HostRestartTarget.Resolve(Dotnet, BaseDirectory,
            new[] { Dotnet, HostDll }, _ => true);

        Assert.NotNull(target);
        Assert.Equal(Path.Combine(BaseDirectory, "ClassIsland.exe"), target!.Value.FileName);
        Assert.Equal("", target.Value.Arguments);
    }

    [Fact]
    public void dotnet加dll启动时复用dotnet与dll并带原参数()
    {
        var target = HostRestartTarget.Resolve(Dotnet, BaseDirectory,
            new[] { Dotnet, HostDll, "--lang", "zh-CN" }, OnlyDll);

        Assert.NotNull(target);
        Assert.Equal(Dotnet, target!.Value.FileName);
        Assert.Equal($"\"{HostDll}\" --lang zh-CN", target.Value.Arguments);
        Assert.Equal(BaseDirectory, target.Value.WorkingDirectory);
    }

    [Fact]
    public void dotnet启动但定位不到dll时拒绝重启()
    {
        Assert.Null(HostRestartTarget.Resolve(Dotnet, BaseDirectory,
            new[] { Dotnet }, OnlyDll));
        // 参数里有 dll 但文件不存在（被更新流程换名）同样拒绝，不猜路径。
        Assert.Null(HostRestartTarget.Resolve(Dotnet, BaseDirectory,
            new[] { Dotnet, @"C:\ClassIsland\Gone.dll" }, _ => false));
    }

    [Fact]
    public void 非dotnet进程路径直接作为宿主()
    {
        var target = HostRestartTarget.Resolve(@"D:\ClassIsland\ClassIsland.exe", @"D:\ClassIsland",
            new[] { @"D:\ClassIsland\ClassIsland.exe" }, p => p == @"D:\ClassIsland\ClassIsland.exe");

        Assert.NotNull(target);
        Assert.Equal(@"D:\ClassIsland\ClassIsland.exe", target!.Value.FileName);
    }

    [Fact]
    public void 拼出的start命令把参数放在exe引号之外()
    {
        var target = new HostRestartTarget(Dotnet, $"\"{HostDll}\" --lang zh-CN", BaseDirectory);
        var command = target.BuildStartCommand(7);

        Assert.StartsWith("/c timeout /t 7 /nobreak >nul & start \"\"", command, StringComparison.Ordinal);
        Assert.Contains($"start \"\" \"{Dotnet}\" \"{HostDll}\" --lang zh-CN", command, StringComparison.Ordinal);
    }

    [Fact]
    public void 无参数目标的start命令只带可执行文件()
    {
        var command = new HostRestartTarget(HostDll, "", BaseDirectory).BuildStartCommand(3);
        Assert.EndsWith($"start \"\" \"{HostDll}\"", command, StringComparison.Ordinal);
    }

    [Fact]
    public void 命令派发器不再使用旧的裸进程路径解析()
    {
        var code = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "src/ClassExland/Features/Bridge/CommandDispatcher.Host.cs"));
        Assert.DoesNotContain("ResolveHostExecutable", code, StringComparison.Ordinal);
        Assert.Contains("HostRestartTarget.Resolve(", code, StringComparison.Ordinal);
        Assert.Contains("已拒绝重启", code, StringComparison.Ordinal);
    }

    private static string FindRepoRoot([System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "")
    {
        var directory = new System.IO.DirectoryInfo(System.IO.Path.GetDirectoryName(sourcePath)!);
        for (var i = 0; i < 6 && directory is not null; i++)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ClassExland.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("找不到仓库根目录。");
    }
}
