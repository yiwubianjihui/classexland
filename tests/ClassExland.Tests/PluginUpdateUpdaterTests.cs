using System.Diagnostics;
using ClassExland.Updater;
using Xunit;

namespace ClassExland.Tests;

public class PluginUpdateUpdaterTests
{
    [Fact]
    public void 切换成功保留备份并记录成功状态()
    {
        var fixture = new SwitchFixture();
        try
        {
            var result = fixture.Switcher.Execute(fixture.Request);
            Assert.True(result.Success, result.Message);
            Assert.Equal("new", File.ReadAllText(Path.Combine(fixture.Plugin, "new.txt")));
            Assert.False(Directory.Exists(fixture.Staging));
            Assert.Equal("old", File.ReadAllText(Path.Combine(result.BackupPath!, "old.txt")));
            Assert.Equal(1, fixture.RestartCalls);
            Assert.Equal(1, fixture.WaitCalls);
            var state = new PluginUpdateStateStore(fixture.Request.StatePath).Load();
            Assert.Equal(PluginUpdateStage.Succeeded, state.Stage);
            Assert.True(state.NotificationPending);
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public void 切换失败恢复旧目录且不重启()
    {
        var fixture = new SwitchFixture();
        try
        {
            fixture.FailStagingMove = true;
            var result = fixture.Switcher.Execute(fixture.Request);
            Assert.False(result.Success);
            Assert.Equal("old", File.ReadAllText(Path.Combine(fixture.Plugin, "old.txt")));
            Assert.True(Directory.Exists(fixture.Staging));
            Assert.Equal(0, fixture.RestartCalls);
            Assert.Equal(PluginUpdateStage.Failed, new PluginUpdateStateStore(fixture.Request.StatePath).Load().Stage);
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public void 启动失败回滚旧目录并再次启动旧宿主()
    {
        var fixture = new SwitchFixture();
        try
        {
            fixture.Probe.Healthy = false;
            var result = fixture.Switcher.Execute(fixture.Request);
            Assert.False(result.Success);
            Assert.Equal("old", File.ReadAllText(Path.Combine(fixture.Plugin, "old.txt")));
            Assert.False(File.Exists(Path.Combine(fixture.Plugin, "new.txt")));
            Assert.Equal(2, fixture.RestartCalls);
            Assert.False(new PluginUpdateStateStore(fixture.Request.StatePath).Load().NotificationPending);
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public void 暂存被篡改时不移动旧目录()
    {
        var fixture = new SwitchFixture();
        try
        {
            File.AppendAllText(Path.Combine(fixture.Staging, "new.txt"), "tampered");
            var result = fixture.Switcher.Execute(fixture.Request);
            Assert.False(result.Success);
            Assert.Equal(0, fixture.WaitCalls);
            Assert.Equal("old", File.ReadAllText(Path.Combine(fixture.Plugin, "old.txt")));
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public void 安全窗口在切换前关闭则回滚()
    {
        var fixture = new SwitchFixture();
        try
        {
            fixture.Request.SwitchDeadline = DateTimeOffset.UtcNow.AddMinutes(1);
            fixture.Clock.UtcNow = DateTimeOffset.UtcNow.AddMinutes(2);
            var result = fixture.Switcher.Execute(fixture.Request);
            Assert.False(result.Success);
            Assert.Contains("安全窗口", result.Message);
            Assert.Equal("old", File.ReadAllText(Path.Combine(fixture.Plugin, "old.txt")));
            Assert.Equal(0, fixture.RestartCalls);
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public void 拒绝跨卷或重叠目录()
    {
        var fixture = new SwitchFixture();
        try
        {
            fixture.Request.StagingDirectory = fixture.Plugin;
            Assert.Throws<InvalidDataException>(() => UpdateDirectorySwitcher.Validate(fixture.Request));
            var otherRoot = Path.GetPathRoot(Path.GetTempPath()) == "C:\\" ? "D:\\update-test" : "C:\\update-test";
            fixture.Request.StagingDirectory = Path.Combine(otherRoot, "stage");
            Assert.Throws<InvalidDataException>(() => UpdateDirectorySwitcher.Validate(fixture.Request));
        }
        finally { fixture.Dispose(); }
    }

    private sealed class SwitchFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ClassExlandTests", Guid.NewGuid().ToString("N"));
        public string Plugin => Path.Combine(Root, "plugins", "ClassExland");
        public string Staging => Path.Combine(Root, "plugins", "staging");
        public UpdaterRequest Request { get; }
        public FakeProbe Probe { get; } = new();
        public FakeTimeProvider Clock { get; } = new();
        public int WaitCalls { get; private set; }
        public int RestartCalls { get; private set; }
        public bool FailStagingMove { get; set; }
        public UpdateDirectorySwitcher Switcher { get; }

        public SwitchFixture()
        {
            Directory.CreateDirectory(Plugin);
            Directory.CreateDirectory(Staging);
            File.WriteAllText(Path.Combine(Plugin, "old.txt"), "old");
            File.WriteAllText(Path.Combine(Staging, "new.txt"), "new");
            var metadata = StagedUpdate.Create("unused", new string('a', 64), Staging, new PackageMetadata(
                UpdateProtocol.DefaultPluginId, "1.0.0.22", UpdateProtocol.ExpectedApiVersion, "ClassExland.dll", "ClassExland"));
            metadata.Save(Staging);
            Request = new UpdaterRequest
            {
                PluginDirectory = Plugin, StagingDirectory = Staging, BackupDirectory = Path.Combine(Root, "backups"),
                StatePath = Path.Combine(Root, "state", "plugin-update-state.json"), Version = "1.0.0.22",
                Sha256 = new string('a', 64), HostProcessId = 1234, HostExecutable = Environment.ProcessPath!,
                HostArguments = new() { "--old" }, HostWorkingDirectory = Path.GetTempPath()
            };
            Switcher = new UpdateDirectorySwitcher(Move, _ => WaitCalls++, _ => { RestartCalls++; return Process.GetCurrentProcess(); }, Clock, Probe);
        }

        private void Move(string source, string target)
        {
            if (FailStagingMove && source == Staging) throw new IOException("simulated switch failure");
            Directory.Move(source, target);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
        }
    }

    private sealed class FakeProbe : IHostRestartProbe
    {
        public bool Healthy { get; set; } = true;
        public bool WaitHealthy(Process process) => Healthy;
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
