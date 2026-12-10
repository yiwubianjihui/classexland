namespace ClassExland.Features.Remote;

/// <summary>上传节流的判定结果；纯逻辑，供轮询与单测共用。</summary>
public enum UploadSkipReason
{
    None,
    /// <summary>同内容已在云端待审队列，发布前不重复上传。</summary>
    AlreadyPending,
    /// <summary>同内容刚上传成功，处于节流窗口。</summary>
    UploadedThrottled,
    /// <summary>同内容上次上传失败，处于重试冷却窗口。</summary>
    AttemptThrottled
}

/// <summary>
/// review 模式下的上传去重。服务端收下待审内容但不推进版本，轮询只与最新云端版本 diff，
/// 5 分钟节流一过就会再次 POST 同一份内容并再次弹 Toast。这里把「内容指纹命中待审记录」
/// 提升为永久抑制（直到本地内容变化或用户显式手动上传），并保留原有的成功/失败节流。
/// </summary>
public static class RemoteUploadDedup
{
    public static UploadSkipReason Decide(
        string contentHash,
        string uploadedHash, DateTimeOffset? uploadedAt,
        string attemptHash, DateTimeOffset? attemptAt,
        string pendingHash,
        bool force,
        DateTimeOffset now,
        TimeSpan throttle)
    {
        if (force || string.IsNullOrWhiteSpace(contentHash)) return UploadSkipReason.None;

        // 待审记录优先于时间窗口：内容没变就一直算同一份待审副本。
        if (!string.IsNullOrWhiteSpace(pendingHash) &&
            string.Equals(pendingHash, contentHash, StringComparison.Ordinal))
            return UploadSkipReason.AlreadyPending;

        if (!string.IsNullOrWhiteSpace(uploadedHash) &&
            string.Equals(uploadedHash, contentHash, StringComparison.Ordinal) &&
            uploadedAt is { } at && now - at < throttle)
            return UploadSkipReason.UploadedThrottled;

        if (!string.IsNullOrWhiteSpace(attemptHash) &&
            string.Equals(attemptHash, contentHash, StringComparison.Ordinal) &&
            attemptAt is { } attempted && now - attempted < throttle)
            return UploadSkipReason.AttemptThrottled;

        return UploadSkipReason.None;
    }

    /// <summary>
    /// 服务端 review 队列是否复用了同一条待审记录（响应 pendingId 与已知 id 相同）。
    /// 命中即表示这次上传没带来新内容：不刷新基线时间、不发通知。
    /// 但本地指纹必须写回（<c>RemoteStateStore.SaveReusedPending</c>），否则基线永远追不上本机状态，
    /// 节流窗口一过就再 POST、再被复用（审查 P2-3）。
    /// 上传前的 AlreadyPending 只比内容指纹，挡不住「本地状态变了但云端归并成同一条候选」。
    /// </summary>
    public static bool ReusedPendingRecord(string? knownPendingId, string? responsePendingId)
        => !string.IsNullOrWhiteSpace(knownPendingId)
           && !string.IsNullOrWhiteSpace(responsePendingId)
           && string.Equals(knownPendingId, responsePendingId, StringComparison.Ordinal);
}

/// <summary>通知去重：只按内容指纹记住上次已通知过的同步事件，跨重启、跨合并窗口有效。</summary>
public static class RemoteNoticeDedup
{
    public static bool ShouldSkip(string? lastKey, string? key)
        => !string.IsNullOrWhiteSpace(key)
           && string.Equals(lastKey, key, StringComparison.Ordinal);

    /// <summary>审计/日志用的短指纹，避免把完整哈希刷进日志。</summary>
    public static string Short(string? key)
        => string.IsNullOrWhiteSpace(key) ? "" :
           (key.Length <= 8 ? key : key[..8]);
}
