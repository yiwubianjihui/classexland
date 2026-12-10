using ClassExland.Features.Remote;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 变化快照的保留上限（Task G）。19 班现场在 Backups/changes 下堆了 114 个目录 / 24 MB，
/// 全部来自「没有实际改动也上传」的抖动；抖动已修，但历史增长仍需封顶。
/// </summary>
public class ChangeBackupRetentionTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "cx-backup-keep-" + Guid.NewGuid().ToString("N"));

    private string BackupDirectory => Path.Combine(_root, "Backups");
    private string ChangesDirectory => Path.Combine(BackupDirectory, "changes");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录留给系统回收 */ }
    }

    private void SeedOldSnapshots(int count)
    {
        Directory.CreateDirectory(ChangesDirectory);
        for (var i = 1; i <= count; i++)
        {
            // 名字是定宽时间戳，按序名字即按序时间；这里造 20261210-00000{i}-000 这类旧快照。
            var dir = Path.Combine(ChangesDirectory, $"20261210-0{i:D5}00-000");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "bell.json"), "{\"items\":[]}");
        }
    }

    [Fact]
    public void 修剪只保留最近若干个目录()
    {
        SeedOldSnapshots(ConfigDiffBackup.KeepChangeBackups + 5);

        var removed = ConfigDiffBackup.PruneChangeBackups(BackupDirectory);

        Assert.Equal(5, removed);
        var left = Directory.GetDirectories(ChangesDirectory).Select(Path.GetFileName).ToArray();
        Assert.Equal(ConfigDiffBackup.KeepChangeBackups, left.Length);
        Assert.Contains("20261210-00002500-000", left);   // 最新的还在
        Assert.DoesNotContain("20261210-00000100-000", left);
    }

    [Fact]
    public void 未超上限时不删任何东西()
    {
        SeedOldSnapshots(3);
        Assert.Equal(0, ConfigDiffBackup.PruneChangeBackups(BackupDirectory));
        Assert.Equal(3, Directory.GetDirectories(ChangesDirectory).Length);
    }

    [Fact]
    public void 没有备份目录时修剪是安全的()
    {
        Assert.Equal(0, ConfigDiffBackup.PruneChangeBackups(Path.Combine(_root, "missing")));
    }

    [Fact]
    public void 备份动作本身会顺带修剪历史()
    {
        SeedOldSnapshots(ConfigDiffBackup.KeepChangeBackups + 6);
        var source = Path.Combine(_root, "bell.json");
        File.WriteAllText(source, "{\"items\":[1]}");

        var copied = ConfigDiffBackup.BackupChanges(BackupDirectory, new[] { source });

        Assert.Single(copied);
        Assert.Equal(ConfigDiffBackup.KeepChangeBackups, Directory.GetDirectories(ChangesDirectory).Length);
        Assert.True(File.Exists(copied[0]));
    }

    [Fact]
    public void 自定义上限至少保留一份()
    {
        SeedOldSnapshots(4);
        ConfigDiffBackup.PruneChangeBackups(BackupDirectory, keep: 0);
        Assert.True(Directory.GetDirectories(ChangesDirectory).Length >= 1);
    }
}
