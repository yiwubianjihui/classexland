using System.Text.Json;
using ClassExland.Updater;
using Xunit;

namespace ClassExland.Tests;

public class PluginUpdateStateTests
{
    [Fact]
    public void 状态持久化只保存版本哈希阶段与路径摘要()
    {
        var path = Path.Combine(Path.GetTempPath(), "ClassExlandTests", Guid.NewGuid().ToString("N"), "plugin-update-state.json");
        try
        {
            var store = new PluginUpdateStateStore(path);
            var state = store.Save(new PluginUpdateState
            {
                CurrentVersion = "1.0.0.21", LatestVersion = "1.0.0.22", Sha256 = new string('a', 64),
                Stage = PluginUpdateStage.RestartPending, InstalledPathDigest = "installed", StagedPathDigest = "staged",
                BackupPathDigest = "backup", NotificationPending = true
            });
            var loaded = store.Load();
            Assert.Equal(state.Stage, loaded.Stage);
            Assert.True(loaded.NotificationPending);
            var json = File.ReadAllText(path);
            Assert.DoesNotContain("Bearer", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PluginDirectory", json);
            Assert.DoesNotContain("StagingDirectory", json);
            File.WriteAllText(path, "broken");
            Assert.Equal(PluginUpdateStage.Idle, store.Load().Stage);
        }
        finally { if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void 路径摘要稳定且不泄露原路径()
    {
        var path = Path.Combine(Path.GetTempPath(), "secret-install-directory");
        var digest = UpdateProtocol.HashPath(path);
        Assert.Equal(16, digest.Length);
        Assert.Equal(digest, UpdateProtocol.HashPath(path));
        Assert.DoesNotContain("secret", digest);
    }
}
