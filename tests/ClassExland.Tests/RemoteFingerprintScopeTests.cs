using ClassExland.Contracts;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 指纹作用域回归（1.0.0.45 修复「课表右侧文字反复跳动」的根因）。
/// 1.0.0.44 及更早：指纹恒含 core:* 键，上传集合却按 EnableCoreConfigSync 裁剪，
/// 于是宿主每写一次 Settings.json 本机都被判成「有改动」，轮询反复上传同样的内容。
/// </summary>
public class RemoteFingerprintScopeTests
{
    [Fact]
    public void HashAll_关闭核心同步时不含任何core键()
    {
        var root = NewRoot();
        try
        {
            var config = NewDataLayout(root);
            var hashes = RemoteLocalSnapshot.HashAll(new PluginPaths(config), includeCore: false);

            Assert.All(hashes.Keys, k => Assert.False(RemoteLocalSnapshot.IsCoreKey(k), $"不应含核心键 {k}"));
            Assert.Equal(RemoteLocalSnapshot.HashDirectory(config).Count, hashes.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void HashAll_开启核心同步时才带核心配置()
    {
        var root = NewRoot();
        try
        {
            var config = NewDataLayout(root);
            var off = RemoteLocalSnapshot.HashAll(new PluginPaths(config), includeCore: false);
            var on = RemoteLocalSnapshot.HashAll(new PluginPaths(config), includeCore: true);

            Assert.True(on.Count > off.Count);
            Assert.Contains(RemoteLocalSnapshot.CoreSettingsKey, on.Keys);
            Assert.DoesNotContain(RemoteLocalSnapshot.CoreSettingsKey, off.Keys);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Restrict_旧基线里的core键不再被当成删除()
    {
        var root = NewRoot();
        try
        {
            var config = NewDataLayout(root);
            var paths = new PluginPaths(config);
            var legacy = RemoteLocalSnapshot.HashAll(paths, includeCore: true);
            var current = RemoteLocalSnapshot.HashAll(paths, includeCore: false);

            // 这就是 bug 的形状：内容一个字没改，却报「4 个文件被删除」。
            Assert.True(RemoteLocalSnapshot.HasChanges(legacy, current));
            // 按作用域裁剪后即恢复干净。
            Assert.False(RemoteLocalSnapshot.IsDirtyInScope(legacy, current, includeCore: false));
            Assert.Empty(RemoteLocalSnapshot.Restrict(legacy, includeCore: false)
                .Keys.Where(RemoteLocalSnapshot.IsCoreKey));
            // 插件键的删除检测不能被裁剪掉：真的少一个文件时仍要算脏。
            File.Delete(paths.Get(ConfigFiles.Bell));
            Assert.True(RemoteLocalSnapshot.IsDirtyInScope(legacy,
                RemoteLocalSnapshot.HashAll(paths, includeCore: false), includeCore: false));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 迁移_旧state收敛键集并保住待审抑制()
    {
        var root = NewRoot();
        try
        {
            var config = NewDataLayout(root);
            var paths = new PluginPaths(config);
            var legacy = RemoteLocalSnapshot.HashAll(paths, includeCore: true);
            var legacyCombined = RemoteLocalSnapshot.CombineHash(legacy);

            var state = new RemoteStateStore(paths);
            Assert.True(state.SaveUploaded("head-1", "v1", legacy, legacyCombined));
            Assert.True(state.MarkPendingUpload(legacyCombined, "v1"));
            Assert.True(state.MarkUploadAttempt(legacyCombined));

            Assert.True(new RemoteStateStore(paths).MigrateFingerprintScope(includeCore: false));

            var scoped = RemoteLocalSnapshot.HashAll(paths, includeCore: false);
            var scopedCombined = RemoteLocalSnapshot.CombineHash(scoped);
            var reloaded = new RemoteStateStore(paths);

            // 键集与三个组合哈希全部落到新作用域，待审抑制的等式重新成立。
            Assert.All(reloaded.LoadLocalHashes().Keys, k => Assert.False(RemoteLocalSnapshot.IsCoreKey(k)));
            Assert.Equal(scopedCombined, reloaded.LoadPendingUpload().Hash);
            Assert.Equal(scopedCombined, reloaded.LoadUploadedHash());
            Assert.Equal(scopedCombined, reloaded.LoadUploadAttempt().Hash);

            // 幂等：第二次无需改写。
            Assert.False(reloaded.MigrateFingerprintScope(includeCore: false));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 迁移_上传后本地已改动时不伪造待审抑制()
    {
        var root = NewRoot();
        try
        {
            var config = NewDataLayout(root);
            var paths = new PluginPaths(config);
            var legacy = RemoteLocalSnapshot.HashAll(paths, includeCore: true);
            var legacyCombined = RemoteLocalSnapshot.CombineHash(legacy);
            var state = new RemoteStateStore(paths);
            Assert.True(state.SaveUploaded("head-1", "v1", legacy, legacyCombined));
            Assert.True(state.MarkPendingUpload(legacyCombined, "v1"));

            // 上传之后本地又改了：迁移只能把哈希换算法，不能把「已改动的内容」说成仍在待审。
            File.WriteAllText(paths.Get(ConfigFiles.Bell), "{\"after\":\"upload\"}");
            Assert.True(state.MigrateFingerprintScope(includeCore: false));

            var current = RemoteLocalSnapshot.HashAll(paths, includeCore: false);
            Assert.NotEqual(RemoteLocalSnapshot.CombineHash(current), state.LoadPendingUpload().Hash);
            // 基线保留的是上传那一刻的插件哈希，所以这次真实改动仍然算脏、仍然会上报。
            Assert.All(state.LoadLocalHashes().Keys, k => Assert.False(RemoteLocalSnapshot.IsCoreKey(k)));
            Assert.True(RemoteLocalSnapshot.IsDirtyInScope(state.LoadLocalHashes(), current,
                includeCore: false));
            Assert.Contains("bell.json", RemoteLocalSnapshot.DescribeChanges(
                state.LoadLocalHashes(), current));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task 升级后首次同步_保持待审抑制且不覆盖本地()
    {
        var root = NewRoot();
        try
        {
            var config = NewDataLayout(root);
            var paths = new PluginPaths(config);
            var bellPath = paths.Get(ConfigFiles.Bell);
            var bellBefore = File.ReadAllText(bellPath);

            var legacy = RemoteLocalSnapshot.HashAll(paths, includeCore: true);
            var legacyCombined = RemoteLocalSnapshot.CombineHash(legacy);
            var state = new RemoteStateStore(paths);
            Assert.True(state.SaveUploaded("head-1", "v1", legacy, legacyCombined));
            Assert.True(state.MarkPendingUpload(legacyCombined, "v1"));

            var configStore = new RemoteConfigStore(paths);
            Assert.True(configStore.Save(new RemoteConfig
            {
                Enabled = true,
                // 不可解析地址：一旦代码越过去拉清单就会失败，正好证明抑制是在联网之前生效的。
                ServerUrl = "https://unit-host.invalid/remote",
                BearerToken = "unit-test-token",
                EnableCoreConfigSync = false,
                AutoUpload = true,
                CloudWins = true
            }));

            var module = NewModule(paths, configStore, state);
            var report = await module.SyncOnceAsync(configStore.Load());

            Assert.True(report.Ok);
            Assert.Contains(report.Notes, n => n.Contains("待审", StringComparison.Ordinal)
                                               && n.Contains("不覆盖本地", StringComparison.Ordinal));
            Assert.Equal(bellBefore, File.ReadAllText(bellPath));
            // 迁移已落盘：基线不再含 core 键，待审指纹与新作用域对齐。
            Assert.All(state.LoadLocalHashes().Keys, k => Assert.False(RemoteLocalSnapshot.IsCoreKey(k)));
            Assert.Equal(RemoteLocalSnapshot.CombineHash(
                    RemoteLocalSnapshot.HashAll(paths, includeCore: false)),
                state.LoadPendingUpload().Hash);
            // 状态组件按同一指纹显示待审，而不是「发现新版本」。
            Assert.Equal(SyncState.Pending, module.Status.SyncState);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 状态显示的指纹缓存会在文件变化后立即重算()
    {
        var root = NewRoot();
        try
        {
            var config = NewDataLayout(root);
            var paths = new PluginPaths(config);
            var configStore = new RemoteConfigStore(paths);
            Assert.True(configStore.Save(new RemoteConfig
            {
                Enabled = true,
                ServerUrl = "https://unit-host.invalid/remote",
                BearerToken = "unit-test-token"
            }));
            var state = new RemoteStateStore(paths);
            var scoped = RemoteLocalSnapshot.HashAll(paths, includeCore: false);
            Assert.True(state.MarkPendingUpload(RemoteLocalSnapshot.CombineHash(scoped), "v1", "p-1"));
            var module = NewModule(paths, configStore, state);

            // 第一次读状态：内容未变，缓存命中也应判为待审。
            Assert.Equal(SyncState.Pending, module.Status.SyncState);
            // 改一个插件配置后必须立刻不再是同一份待审副本（缓存不能把 mtime/长度变化吞掉）。
            File.WriteAllText(paths.Get(ConfigFiles.Bell), "{\"bells\":2}");
            Assert.NotEqual(SyncState.Pending, module.Status.SyncState);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void 待审记录id跨实例可读并支持服务端复用判定()
    {
        var root = NewRoot();
        try
        {
            var paths = new PluginPaths(NewDataLayout(root));
            var state = new RemoteStateStore(paths);
            Assert.True(state.MarkPendingUpload(new string('A', 16), "v9", "pending-77"));

            var reloaded = new RemoteStateStore(paths);
            Assert.Equal("pending-77", reloaded.LoadPendingUploadId());
            Assert.True(RemoteUploadDedup.ReusedPendingRecord(reloaded.LoadPendingUploadId(), "pending-77"));
            Assert.False(RemoteUploadDedup.ReusedPendingRecord(reloaded.LoadPendingUploadId(), "pending-78"));
            Assert.False(RemoteUploadDedup.ReusedPendingRecord("", "pending-78"));
            Assert.False(RemoteUploadDedup.ReusedPendingRecord("pending-77", ""));

            Assert.True(reloaded.ClearPendingUpload());
            Assert.Equal("", new RemoteStateStore(paths).LoadPendingUploadId());
        }
        finally { Directory.Delete(root, true); }
    }

    private static RemoteSyncModule NewModule(IPluginPaths paths, RemoteConfigStore configStore,
        RemoteStateStore state)
        => new(configStore, state, new RemoteAuditLogger(paths), new SafeConfigWriter(paths),
            new CoreConfigWriter(new SafeConfigWriter(paths), new CorePaths(paths),
                new RemoteAuditLogger(paths)),
            paths, new ServiceCollection().BuildServiceProvider());

    [Fact]
    public void SemanticallyEqual_忽略转义空白与键顺序但识别真实改动()
    {
        Assert.True(RemoteLocalSnapshot.SemanticallyEqual(
            "{\"slot\":\"平日 07:40-08:00\",\"prepSeconds\":120,\"enabled\":true}",
            "{ \"enabled\": true, \"slot\": \"\\u5E73\\u65E5 07:40-08:00\", \"prepSeconds\": 120 }"));
        Assert.True(RemoteLocalSnapshot.SemanticallyEqual(
            "{\"a\":1,\"b\":[1,2,{\"c\":3}]}",
            "{\n  \"b\": [1, 2, {\"c\": 3}],\n  \"a\": 1\n}"));
        Assert.False(RemoteLocalSnapshot.SemanticallyEqual(
            "{\"a\":1,\"b\":2}",
            "{\"a\":1,\"b\":3}"));
        Assert.False(RemoteLocalSnapshot.SemanticallyEqual(
            "{\"a\":[1,2]}",
            "{\"a\":[2,1]}"));
        Assert.True(RemoteLocalSnapshot.SemanticallyEqual("not json", "not json"));
        Assert.False(RemoteLocalSnapshot.SemanticallyEqual("not json", "not json "));
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "cx-fp-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>造一个能同时找到插件配置与宿主 data 目录的目录树（Settings.json + Profiles 在上一层）。</summary>
    private static string NewDataLayout(string root)
    {
        var config = Path.Combine(root, "config");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(Path.Combine(root, "Profiles"));
        Directory.CreateDirectory(Path.Combine(root, "Config", "ComponentLayouts"));
        File.WriteAllText(Path.Combine(root, "Settings.json"), "{\"Theme\":\"x\"}");
        File.WriteAllText(Path.Combine(root, "Profiles", "YBH.json"), "{\"Name\":\"YBH\"}");
        File.WriteAllText(Path.Combine(root, "Config", "ComponentLayouts", "Default.json"), "{\"a\":1}");
        File.WriteAllText(Path.Combine(root, "Config", "ComponentLayouts", "offclass.json"), "{\"b\":2}");
        File.WriteAllText(Path.Combine(config, ConfigFiles.Bell), "{\"bells\":1}");
        File.WriteAllText(Path.Combine(config, ConfigFiles.Duty), "{\"duty\":1}");
        File.WriteAllText(Path.Combine(config, "bell-options.json"), "{\"prep\":120}");
        File.WriteAllText(Path.Combine(config, ConfigFiles.Remote),
            "{\"Enabled\":true,\"ServerUrl\":\"https://unit-host.invalid/remote\",\"BearerToken\":\"unit-test-token\"}");
        return config;
    }
}
