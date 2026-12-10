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
///
/// 第二轮（审查 P2-1）补的口径：收敛只写「指纹 + 待审记录」，<b>不</b>把 202 响应里的
/// version/head 当作已应用值写回状态。<c>HeadHash</c> 是合并基线与上传 <c>@base</c> 的取值，
/// 指向一个本机没应用过的 head 会让服务端 fast-forward 直接发布本机快照、回退别人已发布的改动；
/// <c>ServerVersion</c> 被改掉还会让 apply-skip-pending 那条保护恒成立，本机从此拒绝应用云端快照。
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
        Assert.True(state.SaveReusedPending("pending-1", hashes, secondHash));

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
        Assert.True(state.SaveReusedPending("pending-1", hashes, Combined(Paths)));

        // 「这次上传没带来新内容」：成功时间不得前进，否则界面会当成刚上传成功。
        var after = new RemoteStateStore(Paths);
        Assert.Equal(uploadAt, after.LoadLastUploadAt());
        Assert.Equal(successAt, after.LoadLastSuccessfulUploadAt());
        Assert.Equal(uploadedVersion, after.LoadLastUploadedVersion());
        // 但指纹基线与待审记录必须对齐到本次内容。
        Assert.Equal(Combined(Paths), after.LoadUploadedHash());
        Assert.Equal(Combined(Paths), after.LoadPendingUpload().Hash);
        // 待审记录登记的版本仍是「创建这条待审时」的 v1，不能被复用响应改成别的值。
        Assert.Equal("v1", after.LoadPendingUpload().ServerVersion);
    }

    [Fact]
    public void 复用收敛的空指纹与空内容不写盘()
    {
        WriteConfigs();
        var state = new RemoteStateStore(Paths);
        Assert.False(state.SaveReusedPending("pending-1",
            RemoteLocalSnapshot.HashAll(Paths, false), ""));
        Assert.False(state.SaveReusedPending("pending-1",
            RemoteLocalSnapshot.HashAll(Paths, false), "   "));
    }

    [Fact]
    public void 上传侧reused分支只写指纹_不传未应用的head与版本()
    {
        var code = SourceOf("src/ClassExland/Features/Remote/RemoteSyncModule.Upload.cs");
        var at = code.IndexOf("if (reused)", StringComparison.Ordinal);
        Assert.True(at > 0, "找不到服务端复用待审的分支");

        // 分支体到「刷新成功时间」那行为止：中间不得出现成功时间、基线时间戳或通知。
        var tail = code.IndexOf("result.UploadedAt = DateTimeOffset.Now;", at, StringComparison.Ordinal);
        Assert.True(tail > at, "复用分支之后应仍有正常 202 的成功时间刷新");
        var block = code.Substring(at, tail - at);
        // 收敛写入只吃 pendingId + 指纹：head/version 根本没有入口（审查 P2-1）。
        Assert.Contains("SaveReusedPending(pendingId, hashes, contentHash)", block, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveReusedPending(result.Head", block, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveReusedPending(responseVersion", block, StringComparison.Ordinal);
        Assert.Contains("return result;", block, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveUploaded(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("SavePolled(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("MarkPendingUpload(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("ClearPendingUpload(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("NotifySyncCompleted(", block, StringComparison.Ordinal);
        Assert.DoesNotContain("result.UploadedAt", block, StringComparison.Ordinal);

        // 状态层的写入方法也不得再碰 head / server version 这两个字段。
        var store = SourceOf("src/ClassExland/Features/Remote/RemoteStateStore.cs");
        var saveAt = store.IndexOf("public bool SaveReusedPending(", StringComparison.Ordinal);
        Assert.True(saveAt > 0, "找不到 SaveReusedPending");
        var saveEnd = store.IndexOf("\n    public ", saveAt + 10, StringComparison.Ordinal);
        var saveBody = store.Substring(saveAt, saveEnd - saveAt);
        Assert.DoesNotContain("doc.HeadHash", saveBody, StringComparison.Ordinal);
        Assert.DoesNotContain("doc.ServerHead", saveBody, StringComparison.Ordinal);
        Assert.DoesNotContain("doc.ServerVersion", saveBody, StringComparison.Ordinal);
        Assert.DoesNotContain("doc.PendingServerVersion", saveBody, StringComparison.Ordinal);
    }

    [Fact]
    public void 服务端已发布新版本时的复用_不把未应用的head写进合并基线()
    {
        WriteConfigs();
        var state = new RemoteStateStore(Paths);
        // 本机上传过一版并登记了待审：这条 pending 是在服务端 v1 / head h1 时创建的。
        var firstHash = Combined(Paths);
        Assert.True(state.SaveUploaded("h1", "v1", RemoteLocalSnapshot.HashAll(Paths, false), firstHash));
        Assert.True(state.MarkPendingUpload(firstHash, "v1", "pending-1"));
        var baseHead = state.LoadHead();
        var baseServerVersion = state.LoadServerVersion();
        Assert.Equal("h1", baseHead);
        Assert.Equal("v1", baseServerVersion);

        // 期间别人发布了 v2 / h2，本机尚未轮询到；本机此时又发生一次「复用同一 pending」的上传，
        // 202 响应带回来的 version/head 是服务端的当前值，本机一份都没应用过。
        File.WriteAllBytes(Paths.Get(ConfigFiles.Lucky), new byte[] { 0xEF, 0xBB, 0xBF });
        var hashes = RemoteLocalSnapshot.HashAll(Paths, false);
        Assert.True(state.SaveReusedPending("pending-1", hashes, Combined(Paths)));

        // 合并基线与上传 base 仍指向本机真正应用过的 h1：
        // _mergeBase 里没有 h2 的原文（只有 SaveApplied 才 Save），换成 h2 会让三方合并失去基线；
        // @base=h2 又会让服务端在 base 命中时 fast-forward 发布本机快照，回退别人已发布的改动。
        var after = new RemoteStateStore(Paths);
        Assert.Equal(baseHead, after.LoadHead());
        Assert.Equal(baseServerVersion, after.LoadServerVersion());
        Assert.NotEqual("h2", after.LoadHead());

        // 待审记录登记的版本仍是创建时的 v1，而不是响应带回来的 v2。
        Assert.Equal("v1", after.LoadPendingUpload().ServerVersion);
        // 收敛仍然达成：不判脏，且同一内容不会再 POST。
        Assert.False(RemoteLocalSnapshot.IsDirtyInScope(
            after.Snapshot().LocalHashes, RemoteLocalSnapshot.HashAll(Paths, false), false));
        Assert.Equal(UploadSkipReason.AlreadyPending, RemoteUploadDedup.Decide(
            Combined(Paths), after.LoadUploadedHash(), after.LoadLastUploadAt(),
            "", null, after.LoadPendingUpload().Hash,
            force: false, DateTimeOffset.Now, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void 轮询到新版本后待审抑制解除_本机照常应用云端快照()
    {
        WriteConfigs();
        var state = new RemoteStateStore(Paths);
        var firstHash = Combined(Paths);
        Assert.True(state.SaveUploaded("h1", "v1", RemoteLocalSnapshot.HashAll(Paths, false), firstHash));
        Assert.True(state.MarkPendingUpload(firstHash, "v1", "pending-1"));

        // 复用上传：本次 202 响应带回来的正是服务端已发布的 v2/h2，而本机一份都没应用过。
        // 修复后 SaveReusedPending 根本没有 head/version 参数，这两个值没有写入口。
        File.WriteAllBytes(Paths.Get(ConfigFiles.Lucky), new byte[] { 0xEF, 0xBB, 0xBF });
        var contentHash = Combined(Paths);
        Assert.True(state.SaveReusedPending("pending-1", RemoteLocalSnapshot.HashAll(Paths, false), contentHash));
        var afterReuse = new RemoteStateStore(Paths);
        var reusedServerVersion = afterReuse.LoadServerVersion();
        var reusedHead = afterReuse.LoadHead();
        var (reusePendingHash, reusePendingVersion) = afterReuse.LoadPendingUpload();

        // 复用之后、轮询之前：待审保护应当仍然成立（内容就是刚上传那份，不能被旧快照抹掉）。
        Assert.True(RemoteUploadDedup.SuppressesCloudApply(
            reusePendingHash, contentHash, reusePendingVersion, reusedServerVersion));

        // 轮询看到别人已发布 v2/h2 → ServerVersion 前进 → 抑制自动解除，本机应用云端快照。
        // SavePolled 只推进 ServerHead（服务端当前值的展示字段），不动 LoadHead 那条已应用基线。
        Assert.True(state.SavePolled("v2", "e2", "h2"));
        var reloaded = new RemoteStateStore(Paths);
        var (stillPendingHash, stillPendingVersion) = reloaded.LoadPendingUpload();
        Assert.False(RemoteUploadDedup.SuppressesCloudApply(
            stillPendingHash, contentHash, stillPendingVersion, reloaded.LoadServerVersion()),
            "服务端版本已前进时仍抑制，等于本机永远拒绝应用云端快照（旧写法把 ServerVersion 提前改成响应里的 v2，"
            + "轮询到 v2 后 pendingVersion == ServerVersion 恒成立）");

        // 复用响应没有污染状态：轮询前 ServerVersion 仍是本机真正用过的 v1，合并基线仍是 h1。
        Assert.Equal("v1", reusedServerVersion);
        Assert.Equal("h1", reusedHead);
        Assert.Equal("h1", reloaded.LoadHead());
    }

    [Fact]
    public void 待审抑制判定的三个条件缺一不可()
    {
        Assert.True(RemoteUploadDedup.SuppressesCloudApply("p1", "p1", "v1", "v1"));
        // 没有待审记录 → 不抑制。
        Assert.False(RemoteUploadDedup.SuppressesCloudApply("", "p1", "v1", "v1"));
        // 本地内容已变（不再等于待审那份）→ 不抑制。
        Assert.False(RemoteUploadDedup.SuppressesCloudApply("p1", "p2", "v1", "v1"));
        // 服务端已前进 → 不抑制。
        Assert.False(RemoteUploadDedup.SuppressesCloudApply("p1", "p1", "v1", "v2"));
        // 大小写敏感的序号比较：不能因为区域设置误判相等。
        Assert.False(RemoteUploadDedup.SuppressesCloudApply("p1", "P1", "v1", "v1"));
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
