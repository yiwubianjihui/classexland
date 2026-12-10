using System.Runtime.CompilerServices;
using System.Text;
using ClassExland.Contracts;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// audit.log 的容量上限与轮转（Task 建议 7）。原来两个写入方都只有 AppendAllText，
/// 19 班实测已长到 1,842,830 字节 / 7,631 行且只增不减。
/// 同时钉住一个前提：audit.log 不参与同步指纹，裁剪它不会变成新的脏检测源。
/// </summary>
public class AuditLogCapacityTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "cx-logcap-" + Guid.NewGuid().ToString("N"));

    public AuditLogCapacityTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录留给系统回收 */ }
    }

    private PluginPaths Paths => new(_root);

    private string AuditPath => Paths.AuditLogPath;

    [Fact]
    public void 未超上限不动文件_超上限轮转到一代()
    {
        var path = Path.Combine(_root, "audit.log");
        File.WriteAllText(path, new string('x', 1000));

        AuditLogCapacity.TrimIfNeeded(path, maxBytes: 4096);
        Assert.Equal(1000, new FileInfo(path).Length);
        Assert.False(File.Exists(path + ".1"));

        File.WriteAllText(path, new string('x', 5000));
        AuditLogCapacity.TrimIfNeeded(path, maxBytes: 4096);
        Assert.False(File.Exists(path));                 // 整体移到 .1，追加方会重建当前文件
        Assert.True(File.Exists(path + ".1"));
        Assert.Equal(5000, new FileInfo(path + ".1").Length);
    }

    [Fact]
    public void 反复轮转只保留一代_总量恒定()
    {
        var path = Path.Combine(_root, "audit.log");
        for (var round = 0; round < 3; round++)
        {
            File.WriteAllText(path, new string('y', 6000));
            AuditLogCapacity.TrimIfNeeded(path, maxBytes: 4096);
        }
        Assert.True(File.Exists(path + ".1"));
        Assert.False(File.Exists(path + ".2"));          // KeepGenerations=1
        Assert.Equal(6000, new FileInfo(path + ".1").Length);
    }

    [Fact]
    public void 远程审计写满后自动轮转并继续记录()
    {
        var audit = new RemoteAuditLogger(Paths);
        // 先把文件灌到上限大小，下一次写入前应触发轮转。
        File.WriteAllText(AuditPath, new string('z', (int)AuditLogCapacity.MaxBytes));

        audit.Log("apply-skip-pending", "pending=00000000", ok: true);

        Assert.True(File.Exists(AuditPath + ".1"));
        Assert.Equal((int)AuditLogCapacity.MaxBytes, new FileInfo(AuditPath + ".1").Length);
        var current = File.ReadAllText(AuditPath, Encoding.UTF8);
        Assert.Contains("apply-skip-pending", current, StringComparison.Ordinal);
        Assert.True(new FileInfo(AuditPath).Length < 4096, "当前代应当只剩刚写入的这一行");
    }

    [Fact]
    public void 缺失文件与不可写路径都静默跳过()
    {
        AuditLogCapacity.TrimIfNeeded(Path.Combine(_root, "没有这个文件.log"));   // 不抛
        AuditLogCapacity.TrimIfNeeded("");
        var dirAsFile = Path.Combine(_root, "sub");
        Directory.CreateDirectory(dirAsFile);
        AuditLogCapacity.TrimIfNeeded(dirAsFile);                                // 不抛
    }

    [Fact]
    public void 审计日志不参与同步指纹与本地备份集合()
    {
        // 轮转审计日志绝不能把本机判成「配置变脏」，否则修复抖动反而制造新的上传环。
        Assert.DoesNotContain("audit.log", RemoteLocalSnapshot.FileNames);

        File.WriteAllText(Paths.Get(ConfigFiles.Bell), "[]");
        File.WriteAllText(Paths.Get(ConfigFiles.Layout), "{\"Enabled\":true}");
        var baseline = RemoteLocalSnapshot.HashAll(Paths, false);
        var keys = baseline.Keys.ToList();

        File.AppendAllText(AuditPath, new string('q', 200_000) + Environment.NewLine, Encoding.UTF8);
        File.AppendAllText(Paths.Get("remote-audit.log"), "x", Encoding.UTF8);

        var after = RemoteLocalSnapshot.HashAll(Paths, false);
        Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal),
            after.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.False(RemoteLocalSnapshot.IsDirtyInScope(baseline, after, false));
        Assert.DoesNotContain(RemoteLocalSnapshot.ReadAll(Paths).Keys,
            k => k.Contains("audit", StringComparison.OrdinalIgnoreCase));
        // 只看文件名：临时目录名本身可能带 audit 字样，比较整条路径会自己撞上自己。
        Assert.DoesNotContain(RemoteLocalSnapshot.AllLocalPaths(Paths, true),
            p => Path.GetFileName(p).Contains("audit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void 桥接命令审计同样走容量轮转()
    {
        var code = SourceOf("src/ClassExland/Features/Bridge/CommandAudit.cs");
        var write = code.IndexOf("public async Task WriteAsync", StringComparison.Ordinal);
        Assert.True(write > 0);
        var body = code.Substring(write, code.IndexOf("public IReadOnlyList<JsonDocument> ReadRecent", write,
            StringComparison.Ordinal) - write);
        Assert.Contains("AuditLogCapacity.TrimIfNeeded(_paths.AuditLogPath);", body, StringComparison.Ordinal);
        Assert.True(body.IndexOf("AuditLogCapacity.TrimIfNeeded", StringComparison.Ordinal)
                    < body.IndexOf("File.AppendAllTextAsync", StringComparison.Ordinal),
            "必须先轮转再追加，否则这一轮的写入又落在超限文件尾部");
    }

    private static string SourceOf(string relativePath)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), relativePath));

    private static string FindRepoRoot([CallerFilePath] string sourcePath = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(sourcePath)!);
        for (var i = 0; i < 6 && directory is not null; i++)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ClassExland.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("找不到仓库根目录。");
    }
}
