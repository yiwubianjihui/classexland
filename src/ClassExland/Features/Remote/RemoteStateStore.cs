using System.Text.Json;
using ClassExland.Contracts;

namespace ClassExland.Features.Remote;

/// <summary>
/// 记录已应用版本、上传基线、命令成功去重与通知冷却。
/// 文件只存版本/哈希/时间等元数据，绝不存 Bearer、HMAC 或 loopback 访问令牌。
/// </summary>
public sealed class RemoteStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();

    public RemoteStateStore(IPluginPaths paths)
    {
        _path = paths.Get("remote-state.json");
    }

    public (string Version, string ETag) Load()
    {
        var doc = Read();
        return (doc.Version, doc.ETag);
    }

    public string LoadHead() => Read().HeadHash;

    public DateTimeOffset? LoadAppliedAt() => Read().AppliedAt;

    public DateTimeOffset? LoadLastSuccessfulSyncAt() => Read().LastSuccessfulSyncAt;

    public DateTimeOffset? LoadLastSuccessfulUploadAt() => Read().LastSuccessfulUploadAt;

    public DateTimeOffset? LoadLastNotificationAt() => Read().LastNotificationAt;

    public IReadOnlyDictionary<string, string> LoadLocalHashes() => Read().LocalHashes;

    public (string LastConflict, DateTimeOffset? LastUploadAt) LoadUploadInfo()
    {
        var doc = Read();
        return (doc.LastConflict, doc.LastUploadAt);
    }

    /// <summary>仅成功执行的指令 id 可去重；失败与未知结果都不写入。</summary>
    public IReadOnlyList<string> LoadAppliedCommandIds() => Read().AppliedCommandIds;

    public bool MarkCommandApplied(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.AppliedCommandIds.Remove(id);
                doc.AppliedCommandIds.Insert(0, id);
                return Write(doc);
            }
            catch { return false; }
        }
    }

    public bool SaveApplied(string version, string etag, string head = "",
        IReadOnlyDictionary<string, string>? localHashes = null)
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                var now = DateTimeOffset.Now;
                doc.Version = version;
                doc.ETag = etag;
                doc.AppliedAt = now;
                doc.LastSuccessfulSyncAt = now;
                if (!string.IsNullOrEmpty(head)) doc.HeadHash = head;
                doc.ServerVersion = version;
                doc.ServerETag = etag;
                doc.ServerHead = head;
                if (localHashes is not null) doc.LocalHashes = new Dictionary<string, string>(localHashes);
                doc.LastConflict = "";
                doc.PendingUploadHash = "";
                doc.PendingServerVersion = "";
                return Write(doc);
            }
            catch { return false; }
        }
    }

    public bool SaveUploaded(string head, string version, IReadOnlyDictionary<string, string> localHashes,
        string uploadedHash = "")
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                var now = DateTimeOffset.Now;
                doc.HeadHash = head;
                doc.LocalHashes = new Dictionary<string, string>(localHashes);
                doc.LastUploadAt = now;
                doc.LastSuccessfulUploadAt = now;
                doc.ConflictCommit = "";
                doc.ConflictFiles.Clear();
                if (!string.IsNullOrEmpty(uploadedHash)) doc.LastUploadedHash = uploadedHash;
                if (!string.IsNullOrEmpty(version)) doc.LastUploadedVersion = version;
                doc.ServerVersion = doc.LastUploadedVersion;
                doc.ServerHead = head;
                doc.LastConflict = "";
                return Write(doc);
            }
            catch { return false; }
        }
    }

    public bool SavePolled(string version, string etag, string head)
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.ServerVersion = version;
                doc.ServerETag = etag;
                doc.ServerHead = head;
                doc.LastPollAt = DateTimeOffset.Now;
                return Write(doc);
            }
            catch { return false; }
        }
    }

    public DateTimeOffset? LoadLastSyncNoticeAt() => Read().LastSyncNoticeAt;

    /// <summary>上次同步通知的 (类型, 内容指纹, 时间)；指纹用于跨重启、跨合并窗口去重。</summary>
    public (string Kind, string Key, DateTimeOffset? At) LoadLastSyncNotice()
    {
        var doc = Read();
        return (doc.LastSyncNoticeKind, doc.LastSyncNoticeKey, doc.LastSyncNoticeAt);
    }

    /// <summary>记录同步完成通知的时间，用于 60 秒合并窗口（与配置应用的 10 分钟冷却互不干扰）。</summary>
    public bool TryMarkSyncNotice(string kind, DateTimeOffset? at = null, string? key = null)
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.LastSyncNoticeAt = at ?? DateTimeOffset.Now;
                doc.LastSyncNoticeKind = kind;
                // 无指纹的事件（如失败）不覆盖上一条指纹，避免随后同内容待审通知重复弹出。
                if (!string.IsNullOrWhiteSpace(key)) doc.LastSyncNoticeKey = key;
                return Write(doc);
            }
            catch { return false; }
        }
    }

    public bool HasPendingConflicts() => Read().ConflictCommit.Length > 0;

    public (string Commit, IReadOnlyList<string> Files) LoadConflicts()
    {
        var doc = Read();
        return (doc.ConflictCommit, doc.ConflictFiles);
    }

    public bool MarkConflicts(string commit, IEnumerable<string> files)
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.ConflictCommit = commit ?? "";
                doc.ConflictFiles = files.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct().ToList();
                return Write(doc);
            }
            catch { return false; }
        }
    }

    public bool ClearConflicts()
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                if (doc.ConflictCommit.Length == 0 && doc.ConflictFiles.Count == 0) return true;
                doc.ConflictCommit = "";
                doc.ConflictFiles.Clear();
                return Write(doc);
            }
            catch { return false; }
        }
    }

    public (string Hash, DateTimeOffset? At) LoadUploadAttempt()
    {
        var doc = Read();
        return (doc.LastUploadAttemptHash, doc.LastUploadAttemptAt);
    }

    public bool MarkUploadAttempt(string hash)
    {
        if (string.IsNullOrWhiteSpace(hash)) return false;
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.LastUploadAttemptHash = hash;
                doc.LastUploadAttemptAt = DateTimeOffset.Now;
                return Write(doc);
            }
            catch { return false; }
        }
    }

    /// <summary>待审内容指纹与上传时的服务端版本；两者都匹配才阻止覆盖。</summary>
    public (string Hash, string ServerVersion) LoadPendingUpload()
    {
        var doc = Read();
        return (doc.PendingUploadHash, doc.PendingServerVersion);
    }

    public bool MarkPendingUpload(string hash, string serverVersion)
    {
        if (string.IsNullOrWhiteSpace(hash)) return false;
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.PendingUploadHash = hash;
                doc.PendingServerVersion = serverVersion ?? "";
                return Write(doc);
            }
            catch { return false; }
        }
    }

    public bool ClearPendingUpload()
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                if (doc.PendingUploadHash.Length == 0) return true;
                doc.PendingUploadHash = "";
                doc.PendingServerVersion = "";
                return Write(doc);
            }
            catch { return false; }
        }
    }

    /// <summary>上次成功上传的内容指纹，用于「同内容不重复上传」节流。</summary>
    public string LoadUploadedHash() => Read().LastUploadedHash;

    public string LoadLastUploadedVersion() => Read().LastUploadedVersion;

    public DateTimeOffset? LoadLastUploadAt() => Read().LastUploadAt;

    public string LoadServerVersion() => Read().ServerVersion;
    public string LoadServerETag() => Read().ServerETag;
    public DateTimeOffset? LoadLastPollAt() => Read().LastPollAt;

    public bool SaveConflict(string message, string head = "", IReadOnlyDictionary<string, string>? localHashes = null)
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.LastConflict = RemotePublicData.Redact(message.Length > 300 ? message[..300] : message);
                if (!string.IsNullOrEmpty(head)) doc.HeadHash = head;
                if (localHashes is not null) doc.LocalHashes = new Dictionary<string, string>(localHashes);
                return Write(doc);
            }
            catch { return false; }
        }
    }

    /// <summary>持久化冷却。写失败返回 false，调用方不得假装通知已送达。</summary>
    public bool TryMarkNotificationShown(string version, DateTimeOffset? at = null)
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.LastNotificationAt = at ?? DateTimeOffset.Now;
                doc.LastNotifiedVersion = version;
                return Write(doc);
            }
            catch { return false; }
        }
    }

    private StateDoc Read() => ReadUnsafe() ?? new StateDoc();

    private StateDoc? ReadUnsafe()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            return JsonSerializer.Deserialize<StateDoc>(File.ReadAllText(_path), JsonOptions) ?? new StateDoc();
        }
        catch { return null; }
    }

    private bool Write(StateDoc doc)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(doc, JsonOptions));
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch { return false; }
    }

    private sealed class StateDoc
    {
        public string Version { get; set; } = "";
        public string ETag { get; set; } = "";
        public DateTimeOffset AppliedAt { get; set; }
        public DateTimeOffset? LastSuccessfulSyncAt { get; set; }
        public string HeadHash { get; set; } = "";
        public Dictionary<string, string> LocalHashes { get; set; } = new();
        public DateTimeOffset? LastUploadAt { get; set; }
        public DateTimeOffset? LastSuccessfulUploadAt { get; set; }
        public string LastUploadedVersion { get; set; } = "";
        public string LastUploadedHash { get; set; } = "";
        public string LastConflict { get; set; } = "";
        public List<string> AppliedCommandIds { get; set; } = new();
        public string ServerVersion { get; set; } = "";
        public string ServerETag { get; set; } = "";
        public string ServerHead { get; set; } = "";
        public DateTimeOffset? LastPollAt { get; set; }
        public DateTimeOffset? LastNotificationAt { get; set; }
        public DateTimeOffset? LastSyncNoticeAt { get; set; }
        public string LastSyncNoticeKind { get; set; } = "";
        /// <summary>上次已通知的内容指纹；同内容不再弹 Toast（review 模式下尤其重要）。</summary>
        public string LastSyncNoticeKey { get; set; } = "";
        public string LastNotifiedVersion { get; set; } = "";
        /// <summary>上次上传尝试（无论成败）的内容指纹与时间，防止失败时每分钟重试。</summary>
        public string LastUploadAttemptHash { get; set; } = "";
        public DateTimeOffset? LastUploadAttemptAt { get; set; }
        /// <summary>存在未处理的合并冲突：commit + 冲突文件。解决前禁止自动上传覆盖远端。</summary>
        public string ConflictCommit { get; set; } = "";
        public List<string> ConflictFiles { get; set; } = new();
        /// <summary>review 模式下已上传待审的内容指纹；发布前不得用它覆盖本地。</summary>
        public string PendingUploadHash { get; set; } = "";
        /// <summary>上传待审时服务端的版本号，用于判断是否已经发布。</summary>
        public string PendingServerVersion { get; set; } = "";
    }
}
