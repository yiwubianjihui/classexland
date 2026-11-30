using ClassExland.Features.Update;
using ClassExland.Updater;
using Xunit;

namespace ClassExland.Tests;

public class PluginUpdateServiceTests
{
    [Fact]
    public async Task Update_默认自动应用并在安全窗口重启宿主()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.SetPackage(data.BuildPackage());
            using var service = data.CreateService();
            await service.StartAsync(default);
            var result = await service.UpdateAsync(true, false);
            Assert.True(result.Ok, result.Message);
            Assert.Equal(PluginUpdateStage.Applying, result.Stage);
            Assert.Equal(1, data.Environment.StopCalls);
            var request = Assert.Single(data.Launcher.Requests);
            Assert.Equal(data.PluginDirectory, request.PluginDirectory);
            Assert.Equal(1234, request.HostProcessId);
            Assert.Equal(new[] { "--test", "value with space" }, request.HostArguments);
            Assert.True(File.Exists(Path.Combine(request.StagingDirectory, "ClassExland.dll")));
            var persisted = new PluginUpdateStateStore(data.StatePath).Load();
            Assert.Equal(PluginUpdateStage.Applying, persisted.Stage);
            Assert.Equal("1.0.0.22", persisted.LatestVersion);
            Assert.Equal(UpdateProtocol.HashPath(data.PluginDirectory), persisted.InstalledPathDigest);
            Assert.DoesNotContain("token", File.ReadAllText(data.StatePath), StringComparison.OrdinalIgnoreCase);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task Update_关掉自动应用后只暂存等人工确认()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.SetPackage(data.BuildPackage());
            new UpdateOptionsStore(Path.Combine(data.Root, "config", UpdateOptionsStore.FileName))
                .Save(new UpdateOptions { AutoApply = false });
            using var service = data.CreateService();
            await service.StartAsync(default);
            Assert.False(service.Status.AutoApply);
            var result = await service.UpdateAsync(true, false);
            Assert.True(result.Ok, result.Message);
            Assert.True(result.Deferred);
            Assert.Equal(PluginUpdateStage.Staged, result.Stage);
            Assert.Equal(0, data.Environment.StopCalls);
            Assert.Empty(data.Launcher.Requests);
            // 循环里的补偿应用也必须尊重开关。
            await service.TryAutoApplyAsync();
            Assert.Equal(0, data.Environment.StopCalls);
            Assert.Equal(PluginUpdateStage.Staged, service.Status.Stage);
            // 开关打开后同一份暂存包才会被应用。
            var store = new UpdateOptionsStore(Path.Combine(data.Root, "config", UpdateOptionsStore.FileName));
            store.Save(new UpdateOptions { AutoApply = true });
            data.Environment.Current = new(UpdateTimeState.Breaking, DateTimeOffset.UtcNow, null);
            await service.TryAutoApplyAsync();
            Assert.Equal(1, data.Environment.StopCalls);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task 自动应用_上课期间不重启等到课间再补()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.SetPackage(data.BuildPackage());
            data.Environment.Current = new(UpdateTimeState.OnClass, DateTimeOffset.UtcNow, null);
            using var service = data.CreateService();
            await service.StartAsync(default);
            var result = await service.UpdateAsync(true, false);
            Assert.True(result.Ok, result.Message);
            Assert.True(result.Deferred);
            Assert.Equal(0, data.Environment.StopCalls);
            Assert.Empty(data.Launcher.Requests);
            await service.TryAutoApplyAsync();
            Assert.Empty(data.Launcher.Requests);
            data.Environment.Current = new(UpdateTimeState.AfterSchool, DateTimeOffset.UtcNow, null);
            await service.TryAutoApplyAsync();
            Assert.Equal(1, data.Environment.StopCalls);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task 后台自动检查_只暂存且按六小时节流()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.SetPackage(data.BuildPackage());
            new UpdateOptionsStore(Path.Combine(data.Root, "config", UpdateOptionsStore.FileName))
                .Save(new UpdateOptions { AutoApply = false });
            using var service = data.CreateService();
            await service.StartAsync(default);

            var first = await service.AutoCheckOnceAsync();
            Assert.True(first.Ok, first.Message);
            Assert.Equal(PluginUpdateStage.Staged, first.Stage);
            Assert.Equal(0, data.Environment.StopCalls);
            Assert.Empty(data.Launcher.Requests);
            var checkRequests = data.Transport.Urls.Count(url => url.Contains("update.php", StringComparison.Ordinal));
            Assert.Equal(1, checkRequests);

            // 已暂存时不再重复请求，也不会自行应用。
            data.Clock.UtcNow = data.Clock.UtcNow.AddHours(7);
            var second = await service.AutoCheckOnceAsync();
            Assert.True(second.Ok);
            Assert.Equal(PluginUpdateStage.Staged, service.Status.Stage);
            Assert.Equal(checkRequests, data.Transport.Urls.Count(url => url.Contains("update.php", StringComparison.Ordinal)));
            Assert.Equal(0, data.Environment.StopCalls);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task 后台自动检查_间隔未到不发请求且标记文件可关闭()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.Transport.CheckContent = PluginUpdateTestData.SignedManifest("1.0.0.21", false);
            data.Transport.CheckSignature = PluginUpdateTestData.Signature(data.Transport.CheckContent);
            using var service = data.CreateService();
            await service.StartAsync(default);

            var first = await service.AutoCheckOnceAsync();
            Assert.True(first.Ok, first.Message);
            Assert.Equal(PluginUpdateStage.Idle, service.Status.Stage);
            var baseline = data.Transport.Urls.Count;

            var throttled = await service.AutoCheckOnceAsync();
            Assert.True(throttled.Ok);
            Assert.Equal(baseline, data.Transport.Urls.Count);

            File.WriteAllText(Path.Combine(data.Root, "config", PluginUpdateService.AutoCheckDisableFile), "1");
            data.Clock.UtcNow = data.Clock.UtcNow.AddHours(7);
            var disabled = await service.AutoCheckOnceAsync();
            Assert.True(disabled.Ok);
            Assert.Contains("标记文件", disabled.Message);
            Assert.Equal(baseline, data.Transport.Urls.Count);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task 后台自动检查_远程未配置时安静跳过不报失败()
    {
        var data = new PluginUpdateTestData();
        try
        {
            using var service = data.CreateService();
            await service.StartAsync(default);
            File.WriteAllText(Path.Combine(data.Root, "config", "remote.json"), "{}");
            var result = await service.AutoCheckOnceAsync();
            Assert.True(result.Ok);
            Assert.Contains("远程同步未启用", result.Message);
            Assert.Empty(data.Transport.Urls);
            Assert.NotEqual(PluginUpdateStage.Failed, service.Status.Stage);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task Update_同版不下载且applyFalse只读检查()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.Transport.CheckContent = PluginUpdateTestData.SignedManifest("1.0.0.21", false);
            data.Transport.CheckSignature = PluginUpdateTestData.Signature(data.Transport.CheckContent);
            using var service = data.CreateService();
            await service.StartAsync(default);
            var result = await service.UpdateAsync(true, false);
            Assert.True(result.Ok);
            Assert.Equal("当前已是最新版本。", result.Message);
            Assert.Single(data.Transport.Urls);
            Assert.Equal(PluginUpdateStage.Idle, service.Status.Stage);
            var check = await service.UpdateAsync(false, true);
            Assert.False(check.Stage == PluginUpdateStage.Applying);
            Assert.Empty(data.Launcher.Requests);
        }
        finally { data.Dispose(); }
    }

    [Theory]
    [InlineData(UpdateTimeState.OnClass)]
    [InlineData(UpdateTimeState.PrepareOnClass)]
    public async Task Update_上课状态也只暂存不停止宿主(UpdateTimeState state)
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.SetPackage(data.BuildPackage());
            data.Environment.Current = new(state, DateTimeOffset.UtcNow, null);
            using var service = data.CreateService();
            await service.StartAsync(default);
            var result = await service.UpdateAsync(true, false);
            Assert.True(result.Ok);
            Assert.True(result.Deferred);
            // 开关默认打开，但课中/预备铃窗口不能动手，状态停在「待应用」。
            Assert.Equal(PluginUpdateStage.RestartPending, result.Stage);
            Assert.True(service.Status.Staged);
            Assert.Equal(0, data.Environment.StopCalls);
            Assert.Empty(data.Launcher.Requests);
            Assert.True(Directory.Exists(data.Environment.GetStagingDirectory()));
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task Update_临近预备铃延迟而restartNow绕过()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.SetPackage(data.BuildPackage());
            var now = DateTimeOffset.UtcNow;
            data.Environment.Current = new(UpdateTimeState.Breaking, now, now.AddSeconds(30));
            using var service = data.CreateService();
            await service.StartAsync(default);
            Assert.True((await service.UpdateAsync(true, false)).Deferred);
            var result = await service.ApplyStagedAsync(true);
            Assert.True(result.Ok, result.Message);
            Assert.Equal(1, data.Environment.StopCalls);
            Assert.Null(data.Launcher.Requests[0].SwitchDeadline);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task Update_重启前状态突变取消且保持已暂存()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.SetPackage(data.BuildPackage());
            var calls = 0;
            data.Environment.Current = new(UpdateTimeState.Breaking, DateTimeOffset.UtcNow, null);
            // 用会突变的环境包装默认环境：第一次读取安全，之后进入上课。
            var changing = new ChangingEnvironment(data.Environment, () =>
            {
                calls++;
                if (calls >= 2) data.Environment.Current = new(UpdateTimeState.OnClass, DateTimeOffset.UtcNow, null);
            });
            var service = CreateWithEnvironment(data, changing);
            await service.StartAsync(default);
            Assert.True((await service.UpdateAsync(true, false)).Ok);
            var result = await service.ApplyStagedAsync(false);
            Assert.True(result.Deferred);
            Assert.Equal(0, data.Environment.StopCalls);
            Assert.Empty(data.Launcher.Requests);
            Assert.True(service.Status.Staged);
            Assert.Equal(PluginUpdateStage.RestartPending, service.Status.Stage);
            await service.StopAsync(default);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task Update_错HMAC或损坏包均不进入暂存()
    {
        var data = new PluginUpdateTestData();
        try
        {
            using var service = data.CreateService();
            await service.StartAsync(default);
            data.Transport.CheckSignature = new string('0', 64);
            var badSignature = await service.UpdateAsync(true, true);
            Assert.False(badSignature.Ok);
            Assert.Contains("HMAC", badSignature.Message);
            Assert.Single(data.Transport.Urls);
            Assert.Empty(data.Launcher.Requests);

            data.Transport.CheckSignature = PluginUpdateTestData.Signature(data.Transport.CheckContent);
            data.Transport.PackageContent = new byte[] { 1, 2, 3 };
            var corrupt = await service.UpdateAsync(true, true);
            Assert.False(corrupt.Ok);
            Assert.False(Directory.Exists(data.Environment.GetStagingDirectory()));
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task Check_静态下载不携带Bearer并使用ActiveServer()
    {
        var data = new PluginUpdateTestData();
        try
        {
            data.SetPackage(data.BuildPackage());
            using var service = data.CreateService();
            await service.StartAsync(default);
            var result = await service.UpdateAsync(true, true);
            Assert.True(result.Ok, result.Message);
            Assert.StartsWith("https://47.1.1.1/remote/update.php?", data.Transport.Urls[0]);
            Assert.StartsWith("https://47.1.1.1/remote/downloads/test.cipx", data.Transport.Urls[1]);
            Assert.Equal(new[] { false }, data.Transport.DownloadHadBearer);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task Start_消费持久化成功状态只发送一次通知()
    {
        var data = new PluginUpdateTestData();
        try
        {
            new PluginUpdateStateStore(data.StatePath).Save(new PluginUpdateState
            {
                Stage = PluginUpdateStage.Succeeded, CurrentVersion = "1.0.0.21", LatestVersion = "1.0.0.22", NotificationPending = true
            });
            var notifications = new FakeUpdateNotifications();
            using var first = data.CreateService(notifications);
            await first.StartAsync(default);
            Assert.Equal(new[] { "1.0.0.22" }, notifications.Versions);
            Assert.False(first.Status.NotificationPending);
            Assert.Equal(PluginUpdateStage.Succeeded, first.Status.Stage);
            await first.StopAsync(default);
            using var second = data.CreateService(notifications);
            await second.StartAsync(default);
            Assert.Single(notifications.Versions);
            Assert.False(second.Status.NotificationPending);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task Start_上次中断在Applying时按已加载版本收敛()
    {
        var data = new PluginUpdateTestData();
        try
        {
            new PluginUpdateStateStore(data.StatePath).Save(new PluginUpdateState
            {
                Stage = PluginUpdateStage.Applying, CurrentVersion = "1.0.0.21", LatestVersion = "1.0.0.22"
            });
            using var failed = data.CreateService();
            await failed.StartAsync(default);
            Assert.Equal(PluginUpdateStage.Failed, failed.Status.Stage);
            Assert.Contains("中断", failed.Status.LastError);

            new PluginUpdateStateStore(data.StatePath).Save(new PluginUpdateState
            {
                Stage = PluginUpdateStage.Applying, CurrentVersion = "1.0.0.21", LatestVersion = "1.0.0.21"
            });
            var notifications = new FakeUpdateNotifications();
            using var succeeded = data.CreateService(notifications);
            await succeeded.StartAsync(default);
            Assert.Equal(PluginUpdateStage.Succeeded, succeeded.Status.Stage);
            Assert.Equal(new[] { "1.0.0.21" }, notifications.Versions);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public async Task ApplyStaged_没有暂存时失败且不启动进程()
    {
        var data = new PluginUpdateTestData();
        try
        {
            using var service = data.CreateService();
            await service.StartAsync(default);
            var result = await service.ApplyStagedAsync(true);
            Assert.False(result.Ok);
            Assert.Empty(data.Launcher.Requests);
        }
        finally { data.Dispose(); }
    }

    private static PluginUpdateService CreateWithEnvironment(PluginUpdateTestData data, IPluginUpdateEnvironment environment)
    {
        var paths = new ServicePaths(data);
        var store = new ClassExland.Features.Remote.RemoteConfigStore(paths);
        store.Save(new ClassExland.Features.Remote.RemoteConfig
        {
            Enabled = true, ServerUrl = "https://remote.example", ActiveServerUrl = "https://47.1.1.1",
            BearerToken = "token", HmacSecret = PluginUpdateTestData.Secret
        });
        return new PluginUpdateService(store, paths, environment, new FixedClock(), data.Transport, data.Launcher);
    }

    private sealed class ChangingEnvironment(IPluginUpdateEnvironment inner, Action onChange) : IPluginUpdateEnvironment
    {
        public UpdateScheduleSnapshot Snapshot() { onChange(); return inner.Snapshot(); }
        public PluginUpdateInstallation GetInstallation() => inner.GetInstallation();
        public string GetStatePath() => inner.GetStatePath();
        public string GetStagingDirectory() => inner.GetStagingDirectory();
        public string GetBackupDirectory() => inner.GetBackupDirectory();
        public string GetUpdaterRuntimeDirectory() => inner.GetUpdaterRuntimeDirectory();
        public string GetHostExecutable() => inner.GetHostExecutable();
        public bool HostUsesDotnet => inner.HostUsesDotnet;
        public IReadOnlyList<string> GetHostArguments() => inner.GetHostArguments();
        public string GetHostWorkingDirectory() => inner.GetHostWorkingDirectory();
        public int HostProcessId => inner.HostProcessId;
        public void StopHost() => inner.StopHost();
    }

    private sealed class ServicePaths(PluginUpdateTestData data) : ClassExland.Contracts.IPluginPaths
    {
        public string ConfigDirectory => Path.Combine(data.Root, "config");
        public string BackupDirectory => Path.Combine(ConfigDirectory, "Backups");
        public string AuditLogPath => Path.Combine(ConfigDirectory, "audit.log");
        public string CacheDirectory => data.CacheDirectory;
        public string Get(string name) => Path.Combine(ConfigDirectory, name);
    }
}
