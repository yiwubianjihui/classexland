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

    /// <summary>
    /// 上一次成功解析的快照。读失败时沿用它，而不是回退成「什么都没有」：
    /// 空文档会让版本为空的 state 显示成「已同步」，待审抑制也会一起失效。
    /// </summary>
    private StateDoc? _lastGood;
    private bool _cacheValid;
    private DateTime _cachedStamp;
    private long _cachedLength;
    private bool _readFailed;

    public RemoteStateStore(IPluginPaths paths)
    {
        _path = paths.Get("remote-state.json");
    }

    /// <summary>本次读取是否失败（失败时各 Load* 返回的是上一次成功的值）。</summary>
    public bool LastReadFailed
    {
        get { lock (_gate) return _readFailed; }
    }

    /// <summary>
    /// 一次读取拿齐状态展示需要的全部字段。旧实现是 BuildStatus 里连着 8 次 Load*，
    /// 每次都重新解析同一个 JSON 文件，而它跑在 UI 线程上、每 5 秒一次。
    /// </summary>
    public RemoteStateSnapshot Snapshot()
    {
        lock (_gate)
        {
            var doc = Read();
            return new RemoteStateSnapshot(
                doc.Version, doc.ETag, doc.HeadHash, doc.ServerVersion, doc.ServerETag,
                new Dictionary<string, string>(doc.LocalHashes, StringComparer.Ordinal),
                doc.PendingUploadHash, doc.PendingServerVersion, doc.PendingUploadId,
                doc.LastConflict, doc.ConflictCommit,
                doc.LastUploadAt, doc.LastSuccessfulUploadAt, doc.LastSuccessfulSyncAt,
                ReadFailed: _readFailed);
        }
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
                // 应用新版本后整条待审记录都失效：指纹、登记时服务端版本、待审 id 一并清掉，
                // 避免后续复用时残留的旧 pendingId 被误判为「服务端复用了同一条待审」。
                doc.PendingUploadHash = "";
                doc.PendingServerVersion = "";
                doc.PendingUploadId = "";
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

    /// <summary>
    /// 服务端把本次上传合进了同一条待审记录（pendingId 未变）时使用的收敛写入：
    /// 只把「刚上传的指纹」记成本地基线与待审指纹，<b>不</b>刷新 LastUploadAt / LastSuccessfulUploadAt，
    /// 也不推进 LastUploadedVersion、不发通知。
    /// 少了这一步，指纹集合与上传集合不一致（空白或仅 BOM 的配置文件、两次读取之间的写入）时
    /// 本机永远判脏 → 5 分钟节流一过再 POST、再被复用，形成静默重试环（审查 P2-3）。
    ///
    /// <b>故意不接受、也不写入响应里的 version/head</b>（审查 P2-1）：
    /// <list type="bullet">
    /// <item><description><c>HeadHash</c> 是「本机真正应用过的那份远端树」的键——合并基线按它取原文
    /// （<c>RemoteSyncModule.cs:661</c> 的 <c>_mergeBase.Load(_state.LoadHead())</c>），上传时又作为
    /// <c>@base</c> 发给服务端（<c>RemoteSyncModule.Upload.cs:303</c>）。而 202 响应里的 head 是服务端
    /// 当时的值，本机从没应用过它，<c>_mergeBase</c> 里也没有这份原文（只有 <c>SaveApplied</c> 才会
    /// <c>_mergeBase.Save</c>）。写进来等于把基线换成一份不存在的树，并把一个未应用的 head 当作 base
    /// 上报——服务端在 base 命中时按 fast-forward 直接发布本机快照，别人已发布的改动就被回退了。</description></item>
    /// <item><description><c>ServerVersion</c> 只能由「轮询到」或「应用成功」推进。复用响应把它改掉，会让
    /// <c>pendingVersion == LoadServerVersion()</c> 这条待审保护恒成立，本机从此拒绝应用云端快照。</description></item>
    /// <item><description><c>PendingServerVersion</c> 保持「登记这条待审时服务端所处的版本」，
    /// 才是待审保护要比较的那个值。</description></item>
    /// </list>
    /// 抑制本身不依赖这三个字段：上传侧 <c>RemoteUploadDedup.Decide</c> 只比
    /// <c>PendingUploadHash == contentHash</c>，判脏只比 <c>LocalHashes</c>，所以不写它们不影响收敛。
    /// </summary>
    public bool SaveReusedPending(string pendingId,
        IReadOnlyDictionary<string, string> localHashes, string contentHash)
    {
        if (string.IsNullOrWhiteSpace(contentHash)) return false;
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.LocalHashes = new Dictionary<string, string>(localHashes, StringComparer.Ordinal);
                // LastUploadedHash 命中 → 时间窗内不再 POST；PendingUploadHash 命中 → 永久抑制到内容真的变化。
                doc.LastUploadedHash = contentHash;
                doc.PendingUploadHash = contentHash;
                doc.PendingUploadId = pendingId ?? "";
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

    /// <summary>服务端 review 队列的记录 id，用于识别「同一条待审被复用」。</summary>
    public string LoadPendingUploadId() => Read().PendingUploadId;

    public bool MarkPendingUpload(string hash, string serverVersion, string? pendingId = null)
    {
        if (string.IsNullOrWhiteSpace(hash)) return false;
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe() ?? new StateDoc();
                doc.PendingUploadHash = hash;
                doc.PendingServerVersion = serverVersion ?? "";
                if (pendingId is not null) doc.PendingUploadId = pendingId;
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
                if (doc.PendingUploadHash.Length == 0 && doc.PendingUploadId.Length == 0) return true;
                doc.PendingUploadHash = "";
                doc.PendingServerVersion = "";
                doc.PendingUploadId = "";
                return Write(doc);
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// 指纹作用域迁移（1.0.0.45 升级用）。旧版本的 LocalHashes 恒含 core:* 键，
    /// 三个组合哈希（待审抑制 / 上传节流 / 失败重试）也是按那份 11 键集合算出来的。
    /// 这里把键集收敛到当前作用域，并且<strong>只在组合哈希确实等于这份键集的
    /// CombineHash 时</strong>才改写它——这正是「上传后本地没再动过」的充要条件，
    /// 于是升级瞬间 review 抑制语义原样保留；若本地早已改动，旧抑制本来就不成立，
    /// 保持原值（永不匹配）才是正确结果。幂等：无需迁移时不落盘。
    /// </summary>
    /// <returns>是否改写了 state 文件。</returns>
    public bool MigrateFingerprintScope(bool includeCore)
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe();
                if (doc is null) return false;

                var legacyCombined = RemoteLocalSnapshot.CombineHash(doc.LocalHashes);
                var scoped = RemoteLocalSnapshot.Restrict(doc.LocalHashes, includeCore);
                var scopedCombined = RemoteLocalSnapshot.CombineHash(scoped);

                var changed = scoped.Count != doc.LocalHashes.Count;
                if (changed) doc.LocalHashes = scoped;
                if (doc.PendingUploadHash == legacyCombined && doc.PendingUploadHash != scopedCombined)
                {
                    doc.PendingUploadHash = scopedCombined;
                    changed = true;
                }
                if (doc.LastUploadedHash == legacyCombined && doc.LastUploadedHash != scopedCombined)
                {
                    doc.LastUploadedHash = scopedCombined;
                    changed = true;
                }
                if (doc.LastUploadAttemptHash == legacyCombined && doc.LastUploadAttemptHash != scopedCombined)
                {
                    doc.LastUploadAttemptHash = scopedCombined;
                    changed = true;
                }
                if (!changed) return false;
                return Write(doc);
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// 1.1.0.4：指纹算法改为语义规范化哈希（见 RemoteFingerprint）。升级时把基线重置为按新算法计算的
    /// 当前本机指纹，并清掉旧算法的待审/节流/抑制指纹，避免旧哈希与新哈希永远不相等而反复上传。
    /// </summary>
    public bool MigrateHashScheme(int scheme, Func<Dictionary<string, string>> computeCurrent)
    {
        lock (_gate)
        {
            try
            {
                var doc = ReadUnsafe();
                if (doc is null || doc.HashScheme == scheme) return false;
                var current = computeCurrent();
                var sameBaseline = current.Count == doc.LocalHashes.Count
                                   && current.All(pair => doc.LocalHashes.TryGetValue(pair.Key, out var old)
                                                          && string.Equals(old, pair.Value, StringComparison.Ordinal));
                doc.HashScheme = scheme;
                if (!sameBaseline)
                {
                    doc.LocalHashes = current;
                    doc.PendingUploadHash = "";
                    doc.PendingServerVersion = "";
                    doc.PendingUploadId = "";
                    doc.LastUploadedHash = "";
                    doc.LastUploadAttemptHash = "";
                }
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

    private StateDoc Read()
    {
        lock (_gate) return ReadUnsafe() ?? new StateDoc();
    }

    /// <summary>
    /// 读磁盘快照。按 (mtime, 长度) 做缓存，命中时返回副本，调用方可以就地改完再写回。
    /// 读失败（文件被占用、JSON 损坏、磁盘异常）时返回上一次成功的快照并置 _readFailed，
    /// 绝不退化成空文档——那会让「版本为空」显示成已同步，并让待审抑制静默失效。
    /// </summary>
    private StateDoc? ReadUnsafe()
    {
        try
        {
            if (!File.Exists(_path))
            {
                _lastGood = null;
                _cacheValid = false;
                _readFailed = false;
                return null;
            }
            var stamp = File.GetLastWriteTimeUtc(_path);
            var length = new FileInfo(_path).Length;
            if (_cacheValid && stamp == _cachedStamp && length == _cachedLength) return _lastGood?.Clone();

            var doc = JsonSerializer.Deserialize<StateDoc>(File.ReadAllText(_path), JsonOptions);
            if (doc is null) throw new InvalidDataException("remote-state.json 解析结果为空。");
            // 合法 JSON 但集合字段写成 null 是真实存在的输入（手工修过文件、旧版本漏写字段）。
            // 必须在这里归一化：否则 Clone() 的 new Dictionary<>(null) 先抛，catch 里再抛一次，
            // 异常直接逃出 ReadUnsafe，整个远程同步停摆（审查 P2-2）。
            doc.NormalizeCollections();
            _lastGood = doc;
            _cachedStamp = stamp;
            _cachedLength = length;
            _cacheValid = true;
            _readFailed = false;
            return doc.Clone();
        }
        catch
        {
            _readFailed = true;
            _cacheValid = false;
            try
            {
                return _lastGood?.Clone();
            }
            catch
            {
                // 连上一次成功的快照都拷不出来（极端损坏）：丢掉它，让下一轮重新解析磁盘，
                // 但绝不把异常抛给调用方——那会让轮询与状态组件一起失效（审查 P2-2）。
                _lastGood = null;
                return null;
            }
        }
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
            _lastGood = doc.Clone();
            _cacheValid = false;
            _readFailed = false;
            return true;
        }
        catch { return false; }
    }

    private sealed class StateDoc
    {
        /// <summary>指纹算法版本；0=旧版原始字节哈希，2=1.1.0.4 语义规范化哈希。</summary>
        public int HashScheme { get; set; }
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
        /// <summary>待审记录 id（服务端 review 队列）。同 id 再次返回表示服务端复用了同一条候选。</summary>
        public string PendingUploadId { get; set; } = "";

        /// <summary>
        /// 浅拷贝 + 集合换皮：缓存命中时把可写副本交给调用方，避免共享实例被就地修改。
        /// 三个集合都要容忍 null——磁盘上的合法 JSON 可能把集合字段写成 null（审查 P2-2）。
        /// </summary>
        public StateDoc Clone()
        {
            var copy = (StateDoc)MemberwiseClone();
            copy.LocalHashes = CloneHashes();
            copy.AppliedCommandIds = AppliedCommandIds is null
                ? new List<string>()
                : new List<string>(AppliedCommandIds);
            copy.ConflictFiles = ConflictFiles is null
                ? new List<string>()
                : new List<string>(ConflictFiles);
            return copy;
        }

        /// <summary>把反序列化出来的 null 集合归一化成空集合（就地，调用后实例可安全使用）。</summary>
        public void NormalizeCollections()
        {
            LocalHashes ??= new Dictionary<string, string>(StringComparer.Ordinal);
            AppliedCommandIds ??= new List<string>();
            ConflictFiles ??= new List<string>();
        }

        private Dictionary<string, string> CloneHashes()
            => LocalHashes is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(LocalHashes, StringComparer.Ordinal);
    }

    /// <summary>
    /// 一次磁盘读取的状态快照，供 RemoteSyncModule.BuildStatus 与 CLI 复用。
    /// ReadFailed=true 表示这一份是「上一次成功的值」，展示方应说明而不是当作实时值。
    /// </summary>
    public sealed record RemoteStateSnapshot(
        string Version,
        string ETag,
        string Head,
        string ServerVersion,
        string ServerETag,
        IReadOnlyDictionary<string, string> LocalHashes,
        string PendingUploadHash,
        string PendingServerVersion,
        string PendingUploadId,
        string LastConflict,
        string ConflictCommit,
        DateTimeOffset? LastUploadAt,
        DateTimeOffset? LastSuccessfulUploadAt,
        DateTimeOffset? LastSuccessfulSyncAt,
        bool ReadFailed);
}
