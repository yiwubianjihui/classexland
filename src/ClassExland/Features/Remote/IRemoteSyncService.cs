namespace ClassExland.Features.Remote;

/// <summary>
/// 远程同步服务契约，供 Bridge 的 remote.status/sync/poll 命令复用。
///
/// 重要：Bridge 按接口全名反射解析，SyncNowAsync/PollOnceAsync 均为【零参数】，
/// 返回值为可直接展示/解析的文本摘要。不要加 CancellationToken 参数。
/// </summary>
public interface IRemoteSyncService
{
    /// <summary>强类型公开状态；字段均为 UI/CLI 可安全展示的数据。</summary>
    RemotePublicStatus Status { get; }

    /// <summary>立即执行一次完整同步（下载 + 校验 + 应用 + 回滚保护）。</summary>
    Task<string> SyncNowAsync();

    /// <summary>只拉取清单并检查版本/etag，不应用任何配置。</summary>
    Task<string> PollOnceAsync();

    /// <summary>把本机现有配置整体上传到服务器（零参数反射契约）。</summary>
    Task<string> UploadNowAsync();

    /// <summary>不重启进程，重新读磁盘配置并热重载预备铃、布局与宿主核心设置（零参数反射契约）。</summary>
    Task<string> ReloadRuntimeAsync();

    /// <summary>版本历史分页；offset 从 0 开始，limit 1..100。</summary>
    Task<RemoteVersionPage> GetVersionsAsync(int offset = 0, int limit = 20, CancellationToken ct = default);

    /// <summary>两个历史提交之间的文本差异。</summary>
    Task<RemoteVersionDiff> GetVersionDiffAsync(string fromVersion, string toVersion, CancellationToken ct = default);

    /// <summary>回滚到指定历史提交；必须显式确认并携带当前 history head 做乐观并发校验。</summary>
    Task<RemoteRollbackResult> RollbackVersionAsync(RemoteRollbackRequest request, CancellationToken ct = default);
}
