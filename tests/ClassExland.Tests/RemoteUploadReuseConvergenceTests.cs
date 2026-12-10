using System.Runtime.CompilerServices;
using ClassExland.Contracts;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 服务端「复用同一条待审记录」之后必须让本地状态收敛（代码审查 P2-3）。
///
/// 触发形状在真实教室里存在：本机有空白/仅 BOM 的配置文件时，指纹集合（HashAll 收录该键）
/// 比上传集合（ReadAll 用 IsNullOrWhiteSpace 跳过）多一项；服务端按上传的 tree 去重，
/// 把这次上传合进同一条 pending 并返回原 pendingId。此时 reused 分支如果只是 return，
/// 本地基线仍停在旧指纹 → 下一轮照样判脏 → 5 分钟重试冷却一过再 POST、再被复用，
/// 形成静默的重复上传环——正是 1.0.0.45 要消灭的那类行为。
/// </summary>
public class RemoteUploadReuseConvergenceTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "cx-reuse-" + Guid.NewGuid().ToString("N"));

    public RemoteUploadReuseConvergenceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录留给系统回收 */ }
    }

    private PluginPaths Paths => new(_root);

    private void WriteConfigs()
    {
        File.WriteAllText(Paths.Get(ConfigFiles.Bell), "[{\"Id\":\"a\",\"Start\":\"08:00\",\"End\":\"08:45\"}]");
        File.WriteAllText(Paths.Get(ConfigFiles.Layout), "{\"Enabled\":true,\"ClassComponentConfig\":\"Default\"}");
    }

    private static string Combined(IPluginPaths paths)
        => RemoteLocalSnapshot.CombineHash(RemoteLocalSnapshot.HashAll(paths, false));

    [Fact]
    public void 空白配置造成指纹集合与上传集合不一致()
    {
        WriteConfigs();
        // 仅 BOM 的文件被 ReadAll 读成空串并跳过，但 HashAll 仍为它记一个指纹键。
        File.WriteAllBytes(Paths.Get(ConfigFiles.Lucky), new byte[] { 0xEF, 0xBB, 0xBF });

        var hashes = RemoteLocalSnapshot.HashAll(Paths, false);
        var files = RemoteLocalSnapshot.ReadAll(Paths);

        Assert.True(hashes.ContainsKey(ConfigFiles.Lucky));
        Assert.False(files.ContainsKey(ConfigFiles.Lucky));
    }

    [Fact]
    public void 复用前的旧状态会再次判脏并再次POST_缺陷复现()
    {
        WriteConfigs();
        var state = new RemoteStateStore(Paths);
        // 第一轮：正常上传并登记待审（服务端给出 pendingId）。
        var firstHash = Combined(Paths);
        Assert.True(state.SaveUploaded("h1", "v1", RemoteLocalSnapshot.HashAll(Paths, false), firstHash));
        Assert.True(state.MarkPendingUpload(firstHash, "v1", "pending-1"));

        // 之后本机冒出一个空白配置：指纹变了、上传的 tree 没变。
        File.WriteAllBytes(Paths.Get(ConfigFiles.Lucky), new byte[] { 0xEF, 0xBB, 0xBF });
        var secondHash = Combined(Paths);
        Assert.NotEqual(firstHash, secondHash);

        // 这就是重试环的两个前提：判脏 + 节流不挡（时间窗已过、待审指纹又不是这一份）。
        Assert.True(RemoteLocalSnapshot.IsDirtyInScope(state.Snapshot().LocalHashes,
            RemoteLocalSnapshot.HashAll(Paths, false), false));
        Assert.Equal(UploadSkipReason.None, RemoteUploadDedup.Decide(
            secondHash, state.LoadUploadedHash(), state.LoadLastUploadAt(),
            "", null, state.LoadPendingUpload().Hash,
            force: false, DateTimeOffset.Now.AddMinutes(6), TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void 复用后写入基线_第二次轮询不判脏也不再上传()
    {
        WriteConfigs();
        var state = new RemoteStateStore(Paths);
        var firstHash = Combined(Paths);
        Assert.True(state.SaveUploaded("h1", "v1", RemoteLocalSnapshot.HashAll(Paths, false), firstHash));
        Assert.True(state.MarkPendingUpload(firstHash, "v1", "pending-1"));

        File.WriteAllBytes(Paths.Get(ConfigFiles.Lucky), new byte[] { 0xEF, 0xBB, 0xBF });
        var hashes = RemoteLocalSnapshot.HashAll(Paths, false);
        var secondHash = RemoteLocalSnapshot.CombineHash(hashes);

        // 修复动作：服务端复用同一条待审时把本次指纹写回基线与待审记录。
        Assert.True(state.SaveReusedPending("h1", "v1", "pending-1", hashes, secondHash));

        // 不判脏 → 自动上传分支根本不进。
        Assert.False(RemoteLocalSnapshot.IsDirtyInScope(
            new RemoteStateStore(Paths).Snapshot().LocalHashes,
            RemoteLocalSnapshot.HashAll(Paths, false), false));

        // 即使因为别的原因又走到上传，待审指纹命中 → 永久抑制，POST 不会再发。
        var reloaded = new RemoteStateStore(Paths);
        Assert.Equal(UploadSkipReason.AlreadyPending, RemoteUploadDedup.Decide(
            secondHash, reloaded.LoadUploadedHash(), reloaded.LoadLastUploadAt(),
            secondHash, DateTimeOffset.Now.AddMinutes(-1), reloaded.LoadPendingUpload().Hash,
            force: false, DateTimeOffset.Now, TimeSpan.FromMinutes(5)));
        Assert.Equal("pending-1", reloaded.LoadPendingUploadId());
        Assert.True(RemoteUploadDedup.ReusedPendingRecord(reloaded.LoadPendingUploadId(), "pending-1"));

        // 真实改动仍能上传：换内容后指纹不同，抑制不该继续挡。
        File.WriteAllText(Paths.Get(ConfigFiles.Bell), "[{\"Id\":\"a\",\"Start\":\"08:00\",\"End\":\"09:00\"}]");
        Assert.Equal(UploadSkipReason.None, RemoteUploadDedup.Decide(
            Combined(Paths), reloaded.LoadUploadedHash(), reloaded.LoadLastUploadAt(),
            "", null, reloaded.LoadPendingUpload().Hash,
            force: false, DateTimeOffset.Now, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void 复用收敛不刷新成功时间与已上传版本()
    {
        WriteConfigs();
        var state = new RemoteStateStore(Paths);
        Assert.True(state.SaveUploaded("h1", "v1", RemoteLocalSnapshot.HashAll(Paths, false), Combined(Paths)));
        Assert.True(state.MarkPendingUpload(Combined(Paths), "v1", "pending-1"));

        var uploadAt = state.LoadLastUploadAt();
        var successAt = state.LoadLastSuccessfulUploadAt();
        var uploadedVersion = state.LoadLastUploadedVersion();
        Assert.NotNull(uploadAt);
        Assert.NotNull(successAt);

        File.WriteAllText(Paths.Get(ConfigFiles.Layout),
            "{\"Enabled\":true,\"ClassComponentConfig\":\"Default\",\"BreakComponentConfig\":\"offclass\"}");
        var hashes = RemoteLocalSnapshot.HashAll(Paths, false);
        Assert.True(state.SaveReusedPending("h2", "v2-preview", "pending-1", hashes, Combined(Paths)));

        // 「这次上传没带来新内容」：成功时间不得前进，否则界面会当成刚上传成功。
        var after = new RemoteStateStore(Paths);
        Assert.Equal(uploadAt, after.LoadLastUploadAt());
        Assert.Equal(successAt, after.LoadLastSuccessfulUploadAt());
        Assert.Equal(uploadedVersion, after.LoadLastUploadedVersion());
        // 但指纹基线与待审记录必须对齐到本次内容。
        Assert.Equal(Combined(Paths), after.LoadUploadedHash());
        Assert.Equal(Combined(Paths), after.LoadPendingUpload().Hash);
        Assert.Equal("v2-preview", after.LoadPendingUpload().ServerVersion);
    }

    [Fact]
    public void 复用收敛的空指纹与空内容不写盘()
    {
        WriteConfigs();
        var state = new RemoteStateStore(Paths);
        Assert.False(state.SaveReusedPending("h1", "v1", "pending-1",
            RemoteLocalSnapshot.HashAll(Paths, false), ""));
        Assert.False(state.SaveReusedPending("h1", "v1", "pending-1",
            RemoteLocalSnapshot.HashAll(Paths, false), "   "));
    }

    [Fact]
    public void 上传侧reused分支只走收敛写入_不通知不刷新时间()
    {
        var code = SourceOf("src/ClassExland/Features/Remote/RemoteSyncModule.Upload.cs");
        var at = code.IndexOf("if (reused)", StringComparison.Ordinal);
        Assert.True(at > 0, "找不到服务端复用待审的分支");

        // 分支体到「刷新成功时间」那行为止：中间不得出现成功时间、基线时间戳或通知。
        var tail = code.IndexOf("result.UploadedAt = DateTimeOffset.Now;", at, StringComparison.Ordinal);
        Assert.True(tail > at, "复用分支之后应仍有正常 202 的成功时间刷新");
        var block = code.Substring(at, tail - at);
        Assert.Contains("state.SaveReusedPending(result.Head, responseVersion, pendingId, hashes, contentHash)",
            block, StringComparison.Ordinal);
        Assert.Contains("return result;", block, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveUploaded(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("ClearPendingUpload(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("NotifySyncCompleted(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("result.UploadedAt", block, StringComparison.Ordinal);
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
