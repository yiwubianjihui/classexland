using ClassExland.Features.Remote;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// remote-state.json 是合法 JSON、但集合字段写成 null 的情况（代码审查 P2-2）。
/// 原来 RemoteStateStore.ReadUnsafe 先记 _lastGood 再 doc.Clone()，Clone 对三个集合直接
/// new Dictionary/List(null) → 抛 ArgumentNullException，catch 里再抛一次，异常逃出 ReadUnsafe，
/// 整个远程同步停摆且不崩溃，只能人工修文件；本轮新增的「读失败保留上次成功快照」保护
/// 在这个输入上反而成了放大器。
/// </summary>
public class RemoteStateNullCollectionsTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "cx-state-null-" + Guid.NewGuid().ToString("N"));

    public RemoteStateNullCollectionsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录留给系统回收 */ }
    }

    private PluginPaths Paths => new(_root);

    private string StatePath => Paths.Get("remote-state.json");

    private const string NullCollectionsJson =
        "{\"Version\":\"v1\",\"ETag\":\"e1\",\"HeadHash\":\"h1\",\"ServerVersion\":\"s1\"," +
        "\"LocalHashes\":null,\"AppliedCommandIds\":null,\"ConflictFiles\":null}";

    [Fact]
    public void 三个集合为null的合法JSON_读取不抛且状态可用()
    {
        File.WriteAllText(StatePath, NullCollectionsJson);
        var state = new RemoteStateStore(Paths);

        var snap = state.Snapshot();          // 旧实现在这里抛 ArgumentNullException
        Assert.Equal("v1", snap.Version);
        Assert.Equal("h1", snap.Head);
        Assert.Equal("s1", snap.ServerVersion);
        Assert.NotNull(snap.LocalHashes);
        Assert.Empty(snap.LocalHashes);
        Assert.False(snap.ReadFailed);
        Assert.Equal("", snap.PendingUploadHash);

        // 其余读取入口同样不得抛。
        Assert.Equal(("v1", "e1"), state.Load());
        Assert.Equal("h1", state.LoadHead());
        Assert.Equal("", state.LoadPendingUploadId());
        Assert.False(state.LastReadFailed);
    }

    [Fact]
    public void 集合为null时迁移与写入照常工作并补齐空集合()
    {
        File.WriteAllText(StatePath, NullCollectionsJson);
        var state = new RemoteStateStore(Paths);

        // 指纹作用域迁移：没有 core 键可裁 → 不改写，但绝不能抛。
        Assert.False(state.MigrateFingerprintScope(includeCore: false));

        Assert.True(state.SavePolled("s2", "e2", "h2"));
        Assert.Equal("s2", new RemoteStateStore(Paths).Snapshot().ServerVersion);

        // 写回磁盘后 null 被归一化成空集合，后续任何读取者拿到的都是可用文档。
        var written = File.ReadAllText(StatePath);
        Assert.Contains("\"LocalHashes\": {}", written);
        Assert.Contains("\"AppliedCommandIds\": []", written);
        Assert.Contains("\"ConflictFiles\": []", written);
    }

    [Fact]
    public void 先读null集合再损坏文件_回退到上一次成功快照()
    {
        File.WriteAllText(StatePath, NullCollectionsJson);
        var state = new RemoteStateStore(Paths);
        Assert.Equal("v1", state.Snapshot().Version);

        Assert.True(state.SavePolled("s2", "e2", "h2"));
        File.WriteAllText(StatePath, "{ 这不是合法 json");

        // 回退快照是实例内的：必须用同一个 store 实例，换新实例等于没有「上一次成功」。
        var fallback = state.Snapshot();
        Assert.True(fallback.ReadFailed);
        // 轮询基线保住了；HeadHash 本来就没被 SavePolled 改动（它写的是 ServerHead）。
        Assert.Equal("s2", fallback.ServerVersion);
        Assert.Equal("e2", fallback.ServerETag);
        Assert.Equal("h1", fallback.Head);
    }

    [Fact]
    public void 空对象JSON与缺字段JSON同样可用()
    {
        File.WriteAllText(StatePath, "{}");
        Assert.Empty(new RemoteStateStore(Paths).Snapshot().LocalHashes);

        File.WriteAllText(StatePath, "{\"LocalHashes\":{\"bell.json\":\"AA\"},\"AppliedCommandIds\":null}");
        var state = new RemoteStateStore(Paths);
        var snap = state.Snapshot();
        Assert.Single(snap.LocalHashes);
        Assert.Equal("AA", snap.LocalHashes["bell.json"]);
    }

    [Fact]
    public void 待审抑制在null集合文件上仍然生效()
    {
        // 这个用例盯的是「读失败退化成本地全脏」的连带后果：待审指纹必须活着。
        File.WriteAllText(StatePath, NullCollectionsJson);
        var state = new RemoteStateStore(Paths);
        Assert.True(state.MarkPendingUpload("ABCD1234ABCD1234", "v1", "pending-1"));

        var reloaded = new RemoteStateStore(Paths);
        Assert.Equal(("ABCD1234ABCD1234", "v1"), reloaded.LoadPendingUpload());
        Assert.Equal("pending-1", reloaded.LoadPendingUploadId());
        Assert.Equal(UploadSkipReason.AlreadyPending, RemoteUploadDedup.Decide(
            "ABCD1234ABCD1234", "", null, "", null, reloaded.LoadPendingUpload().Hash,
            force: false, DateTimeOffset.Now, TimeSpan.FromMinutes(5)));
    }
}
