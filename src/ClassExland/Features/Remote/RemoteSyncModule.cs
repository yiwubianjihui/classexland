using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClassExland.Contracts;
using ClassExland.Features.Layout;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Remote;

/// <summary>
/// 远程配置同步编排。仅在启动时发起一次后台请求（带超时），无网络时静默跳过，
/// 绝不阻塞宿主启动。支持：完整快照 + 指令队列、HTTPS + Bearer + 可选 HMAC、
/// 版本/etag 去重、整份备份、校验失败/下载失败自动回滚、审计、一键停用。
/// </summary>
public sealed partial class RemoteSyncModule : IHostedService, IRemoteSyncService
{
    private readonly RemoteConfigStore _configStore;
    private readonly RemoteStateStore _state;
    private readonly RemoteAuditLogger _audit;
    private readonly SafeConfigWriter _writer;
    private readonly CoreConfigWriter _coreWriter;
    private readonly ICommandDispatcher? _dispatcher;
    private readonly IServiceProvider _services;
    private readonly IPluginPaths _paths;
    private readonly RemoteNotificationService _notifications;
    private readonly RemoteMergeBaseStore _mergeBase;

    private CancellationTokenSource? _lifetime;
    private bool _backgroundStarted;

    /// <summary>
    /// 同步互斥：手动「立即同步」、后台轮询、上传、指令执行必须串行。
    /// 旧实现只有 <c>_busy</c> 标志（仅供界面显示），两条路径能同时进入，
    /// 曾出现手动同步与轮询各做一次整份备份、备份目录反复套娃的情况。
    /// </summary>
    private readonly SemaphoreSlim _syncGate = new(1, 1);

    /// <summary>
    /// 进程级共享 HTTP 客户端：轮询、下载、上传、指令、回报都走同一条 keep-alive 连接。
    /// 教室网络到源站偶发丢包/握手慢，旧实现每个请求新建 HttpClient（每次重新 DNS+TCP+TLS），
    /// 60 秒一次的清单轮询和 10 秒一次的指令轮询频繁撞上超时；复用后通常只在首次建连，
    /// 后续请求在同一连接上完成。配置（地址/代理/超时）变化时按 ConnectionKey 重建，旧实例延后释放。
    /// </summary>
    private readonly object _httpGate = new();
    private RemoteHttpClient? _sharedHttp;
    private string _sharedHttpKey = "";
    private readonly List<RemoteHttpClient> _retiredHttp = new();

    private RemoteHttpClient AcquireHttp(RemoteConfig cfg)
    {
        var key = RemoteEndpoints.ConnectionKey(cfg);
        lock (_httpGate)
        {
            if (_sharedHttp is not null && string.Equals(_sharedHttpKey, key, StringComparison.Ordinal))
                return _sharedHttp;
            if (_sharedHttp is not null) _retiredHttp.Add(_sharedHttp);
            _sharedHttp = new RemoteHttpClient(cfg);
            _sharedHttpKey = key;
            return _sharedHttp;
        }
    }

    private void DisposeHttpClients()
    {
        lock (_httpGate)
        {
            _sharedHttp?.Dispose();
            _sharedHttp = null;
            _sharedHttpKey = "";
            foreach (var http in _retiredHttp) http.Dispose();
            _retiredHttp.Clear();
        }
    }

    /// <summary>当前阶段，仅用于超时/错误消息定位（不做精确同步）。</summary>
    private volatile string _stage = "空闲";

    /// <summary>手动同步总时限：备份 + 下载 + 应用都必须在这之内，避免界面无限「同步中」。</summary>
    private static readonly TimeSpan ManualSyncTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ManualPollTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ManualUploadTimeout = TimeSpan.FromSeconds(60);

    /// <summary>同内容重复上传的最小间隔（review 模式下上传不推进版本，必须自己节流）。</summary>
    private static readonly TimeSpan UploadThrottle = TimeSpan.FromMinutes(5);

    private readonly object _statusGate = new();
    private SyncReport? _lastReport;
    private DateTimeOffset? _lastRunAt;

    /// <summary>
    /// 只表示「用户触发的操作正在进行」（立即同步 / 手动检查 / 手动上传）。
    /// 后台轮询不再置位：它每 60 秒跑一轮、每次约两秒，会让课表右侧的
    /// 「同步中」每分钟闪一次，看起来像一直在同步（1.0.0.44 现场反馈）。
    /// </summary>
    private bool _busy;

    private readonly object _hashGate = new();
    private string _hashStamp = "";
    private string _hashValue = "";
    private bool _hashScope;

    /// <summary>当前内容指纹（受核心开关约束），带 (mtime,长度) 摘要复用，避免 UI 线程反复读 11 个文件。</summary>
    private string CurrentContentHash(bool includeCore)
    {
        var stamp = RemoteLocalSnapshot.FingerprintStamp(_paths, includeCore);
        lock (_hashGate)
        {
            if (stamp == _hashStamp && _hashScope == includeCore && _hashValue.Length > 0) return _hashValue;
        }
        var combined = RemoteLocalSnapshot.CombineHash(RemoteLocalSnapshot.HashAll(_paths, includeCore));
        lock (_hashGate)
        {
            _hashStamp = stamp;
            _hashValue = combined;
            _hashScope = includeCore;
        }
        return combined;
    }

    /// <summary>基线指纹（作用域裁剪后的历史 state），供脏检测与「变更说明」共用同一份键集。</summary>
    private Dictionary<string, string> ScopedBaseline(bool includeCore)
        => RemoteLocalSnapshot.Restrict(_state.LoadLocalHashes(), includeCore);

    private void InvalidateContentHashCache()
    {
        lock (_hashGate) { _hashValue = ""; _hashStamp = ""; }
    }

    /// <summary>
    /// 把 remote-state.json 的基线键集对齐到当前核心同步作用域（见 RemoteStateStore.MigrateFingerprintScope）。
    /// 幂等，且只在确实需要改写时落盘，所以每个入口都能调用：1.0.0.44 升上来要迁一次，
    /// 运行中把 EnableCoreConfigSync 改回去也能立刻对齐，不会留下对不上的待审指纹。
    /// </summary>
    private void EnsureFingerprintScope(bool includeCore)
    {
        var changed = _state.MigrateFingerprintScope(includeCore);
        if (_state.MigrateHashScheme(RemoteFingerprint.SchemeVersion,
                () => RemoteLocalSnapshot.HashAll(_paths, includeCore)))
            changed = true;
        if (changed) InvalidateContentHashCache();
    }

    public RemoteSyncModule(
        RemoteConfigStore configStore,
        RemoteStateStore state,
        RemoteAuditLogger audit,
        SafeConfigWriter writer,
        CoreConfigWriter coreWriter,
        IPluginPaths paths,
        IServiceProvider serviceProvider,
        RemoteNotificationService? notifications = null,
        RemoteMergeBaseStore? mergeBase = null)
    {
        _configStore = configStore;
        _state = state;
        _audit = audit;
        _writer = writer;
        _coreWriter = coreWriter;
        _paths = paths;
        _services = serviceProvider;
        // 命令层可能稍后由 AddCommandBridge 注册，这里用 IServiceProvider 安全解析，缺失也不抛。
        _dispatcher = serviceProvider.GetService(typeof(ICommandDispatcher)) as ICommandDispatcher;
        // 默认关闭 Toast：上课期间改用课表最右侧的轻量状态组件，审计日志照常保留。
        _notifications = notifications ?? new RemoteNotificationService(
            state, configStore, paths, audit, GetDashboardUrl, toastAllowed: () => false);
        _mergeBase = mergeBase ?? new RemoteMergeBaseStore(paths);
    }

    private string GetDashboardUrl()
    {
        var cfg = _configStore.Load();
        if (!cfg.Loopback.Enabled) return "";
        try
        {
            var path = _paths.Get(ConfigFiles.Bridge);
            if (!File.Exists(path)) return "";
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var name in new[] { "WebUrl", "webUrl" })
                if (doc.RootElement.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String)
                    return value.GetString() ?? "";
        }
        catch { /* 看板尚未启动或端点文件不可读 */ }
        return "";
    }

    private bool IsOperational(RemoteConfig cfg) => cfg.CanSync() && !File.Exists(_paths.Get("remote.disabled"));

    private static SyncReport DisabledReport()
    {
        var report = new SyncReport { Ok = false };
        report.Add("远程同步已停用（remote.disabled 或 enabled=false）");
        return report;
    }

    /// <summary>
    /// 是否下发服务端快照。
    /// <paramref name="cloudWins"/> 为 true 时即使本地有未上报改动也下发（云端优先），
    /// 调用方必须先备份并尝试把本地改动上传为候选，否则改动会凭空消失。
    /// </summary>
    public static bool ShouldApplySnapshot(bool needApply, bool localDirty, bool cloudWins = false)
        => needApply && (!localDirty || cloudWins);

    // ---- IRemoteSyncService（反射契约：零参数）----

    public RemotePublicStatus Status => BuildStatus();

    /// <summary>
    /// 不重启进程的远程热重载：重新读磁盘上的 bell / layout / 核心配置。
    /// 由 Bridge 的 remote.reload 命令反射调用，返回可解析的 JSON 摘要。
    /// </summary>
    public async Task<string> ReloadRuntimeAsync()
    {
        var notes = new List<string>();
        try
        {
            var settings = _services.GetService(typeof(Features.Bell.BellSettings)) as Features.Bell.BellSettings;
            if (settings is null)
            {
                notes.Add("预备铃设置服务未注册");
            }
            else
            {
                settings.Reload();
                var writer = _services.GetService(typeof(Features.Bell.BellProfileWriter)) as Features.Bell.BellProfileWriter;
                writer?.ApplySlotPreps();
                var timeline = _services.GetService(typeof(Features.Bell.BellTimelineService)) as Features.Bell.BellTimelineService;
                timeline?.InvalidateSchedule();
                notes.Add("预备铃配置已重载");
            }
        }
        catch (Exception ex)
        {
            notes.Add($"预备铃重载失败：{ex.GetType().Name}: {ex.Message}");
            _audit.Log("remote-reload-bell-fail", ex.Message, ok: false);
        }

        await ReloadLayoutRuntimeAsync(CancellationToken.None).ConfigureAwait(false);
        notes.Add("布局已重载并重应用");

        await RefreshCoreRuntimeAsync(CancellationToken.None).ConfigureAwait(false);
        notes.Add("宿主核心设置已请求重载");

        var ok = !notes.Any(n => n.Contains("失败", StringComparison.Ordinal) ||
                                 n.Contains("未注册", StringComparison.Ordinal));
        _audit.Log("remote-reload", string.Join("；", notes), ok);
        return JsonSerializer.Serialize(new
        {
            ok,
            message = string.Join("；", notes),
            actions = notes
        }, RemoteJson.Options);
    }

    private RemotePublicStatus BuildStatus()
    {
        try
        {
            lock (_statusGate)
            {
                var cfg = _configStore.Load();
                // 一次磁盘读取拿齐全部展示字段；旧实现在这里连着 Load* 八次，每次重新解析同一个文件。
                var snap = _state.Snapshot();
                var version = snap.Version;
                var etag = snap.ETag;
                var lastConflict = snap.LastConflict;
                var lastUploadAt = snap.LastUploadAt;
                var disabledByMarker = File.Exists(_paths.Get("remote.disabled"));
                var enabled = cfg.Enabled && !disabledByMarker;
                var canSync = enabled && cfg.CanSync();
                var lastMessage = _lastReport?.Notes.Count > 0 ? _lastReport.Notes[^1] : "";
                // 读失败且没有任何可用快照时绝不能显示「已同步」：版本为空不是同步完成，是状态未知。
                var stateUnknown = snap.ReadFailed && version.Length == 0;
                var state = !enabled ? SyncState.Disabled
                    : _busy ? SyncState.Syncing
                    : stateUnknown ? SyncState.Failed
                    : _lastReport is { Ok: false } ? SyncState.Failed
                    : _lastReport is { Operation: "upload", Ok: true } ? SyncState.Uploaded
                    : _lastReport is { NeedApply: true } ? SyncState.UpdateAvailable
                    : version.Length > 0 ? SyncState.UpToDate
                    : SyncState.Idle;

                // 待审是本地状态，不依赖「上次报告」：云端版本更新后报告可能被覆盖，
                // 但只要本机内容仍与已上传副本一致，课表组件就该显示「待审」而不是反复提示上传。
                // 指纹集合必须与上传时同作用域，否则升级后同一份内容算出的哈希对不上，抑制会静默失效。
                var pendingHash = snap.PendingUploadHash;
                if (!string.IsNullOrEmpty(pendingHash) &&
                    state is not (SyncState.Disabled or SyncState.Syncing or SyncState.Failed))
                {
                    try
                    {
                        var currentHash = CurrentContentHash(cfg.EnableCoreConfigSync);
                        if (string.Equals(pendingHash, currentHash, StringComparison.Ordinal))
                            state = SyncState.Pending;
                    }
                    catch
                    {
                        // 指纹读取失败时沿用报告状态，不影响宿主。
                    }
                }
                return new RemotePublicStatus
                {
                    Enabled = enabled,
                    DisabledByMarker = disabledByMarker,
                    CanSync = canSync,
                    SyncState = state,
                    StatusText = state switch
                    {
                        SyncState.Disabled => "已停用",
                        SyncState.Syncing => "同步中",
                        SyncState.Failed => stateUnknown ? "状态读取失败" : "同步失败",
                        SyncState.Uploaded => "上传成功",
                        SyncState.UpdateAvailable => "发现新版本",
                        SyncState.Pending => "待审",
                        SyncState.UpToDate => "已同步",
                        _ => canSync ? "待同步" : "配置不完整"
                    },
                    ConfigurationVersion = Safe(NullIfEmpty(version), cfg),
                    ConfigurationETag = Safe(NullIfEmpty(etag), cfg),
                    ConfigurationHead = Safe(NullIfEmpty(snap.Head), cfg),
                    ServerVersion = Safe(NullIfEmpty(snap.ServerVersion), cfg),
                    ServerETag = Safe(NullIfEmpty(snap.ServerETag), cfg),
                    UpdateAvailable = _lastReport?.NeedApply ?? false,
                    LocalDirty = _lastReport?.LocalDirty ?? false,
                    LastRunAt = _lastRunAt,
                    LastSuccessfulSyncAt = snap.LastSuccessfulSyncAt,
                    LastSuccessfulUploadAt = snap.LastSuccessfulUploadAt ?? lastUploadAt,
                    LastSuccessAt = snap.LastSuccessfulSyncAt ?? snap.LastSuccessfulUploadAt,
                    LastOk = _lastReport?.Ok,
                    LastMessage = stateUnknown
                        ? "remote-state.json 读取失败，且没有可用的历史快照（显示的是未知状态，不代表已同步）。"
                        : RemotePublicData.Redact(lastMessage, cfg),
                    LastConflict = RemotePublicData.Redact(lastConflict, cfg),
                    Busy = _busy,
                    StateReadFailed = snap.ReadFailed,
                    CoreSyncEnabled = cfg.EnableCoreConfigSync,
                    SnapshotSyncEnabled = cfg.EnableSnapshotSync,
                    CommandQueueEnabled = cfg.EnableCommandQueue,
                    AutoUpload = cfg.AutoUpload,
                    CloudWins = cfg.CloudWins,
                    LockUi = cfg.LockUi,
                    ProxyMode = cfg.ProxyMode,
                    PollIntervalSeconds = cfg.PollIntervalSeconds,
                    CommandPollSeconds = cfg.CommandPollSeconds,
                    FailedCommandCount = _lastReport?.FailedCommandCount ?? 0
                };
            }
        }
        catch (Exception ex)
        {
            _audit.Log("status-exception", RemotePublicData.Redact($"{ex.GetType().Name}: {ex.Message}"), ok: false);
            return new RemotePublicStatus
            {
                SyncState = SyncState.Failed,
                StatusText = "状态读取失败",
                LastOk = false,
                LastMessage = RemotePublicData.Redact(ex.Message)
            };
        }
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;
    private static string? Safe(string? value, RemoteConfig cfg) => RemotePublicData.Redact(value, cfg);

    public async Task<string> SyncNowAsync()
    {
        var entered = false;
        // 总时限：备份已改为白名单快照（毫秒级），90 秒足够覆盖下载 15s × 多地址 + 应用 + 指令。
        using var timeout = new CancellationTokenSource(ManualSyncTimeout);
        try
        {
            if (!await _syncGate.WaitAsync(ManualSyncTimeout, timeout.Token).ConfigureAwait(false))
                return Summarize(FailureReport($"上一次同步仍未结束（等待超过 {ManualSyncTimeout.TotalSeconds:0} 秒），本次已取消。"));
            entered = true;
            lock (_statusGate) { _busy = true; }
            var cfg = _configStore.Load();
            if (!IsOperational(cfg))
            {
                var disabled = DisabledReport();
                SetLast(disabled);
                return Summarize(disabled);
            }
            var report = await SyncOnceAsync(cfg, timeout.Token).ConfigureAwait(false);
            SetLast(report);
            return Summarize(report);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            var message = $"同步超时（{ManualSyncTimeout.TotalSeconds:0} 秒），已中止在「{_stage}」阶段。";
            _audit.Log("sync-timeout", message, ok: false);
            _notifications.NotifySyncCompleted("failed", null, message);
            var report = FailureReport(message);
            SetLast(report);
            return Summarize(report);
        }
        catch (Exception ex)
        {
            _audit.Log("sync-exception", $"{ex.GetType().Name}: {ex.Message}", ok: false);
            _notifications.NotifySyncCompleted("failed", null, $"同步异常：{ex.Message}");
            var report = FailureReport($"同步异常：{ex.Message}");
            SetLast(report);
            return Summarize(report);
        }
        finally
        {
            if (entered)
            {
                _stage = "空闲";
                lock (_statusGate) { _busy = false; }
                _syncGate.Release();
            }
        }
    }

    public async Task<string> PollOnceAsync()
    {
        var entered = false;
        using var timeout = new CancellationTokenSource(ManualPollTimeout);
        try
        {
            if (!await _syncGate.WaitAsync(ManualPollTimeout, timeout.Token).ConfigureAwait(false))
                return Summarize(FailureReport("上一次同步仍未结束，本次检查已取消。"));
            entered = true;
            lock (_statusGate) { _busy = true; }
            var cfg = _configStore.Load();
            if (!IsOperational(cfg))
            {
                var disabled = DisabledReport();
                SetLast(disabled);
                return Summarize(disabled);
            }
            var report = await PollAsync(cfg, timeout.Token).ConfigureAwait(false);
            SetLast(report);
            return Summarize(report);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            var message = $"检查超时（{ManualPollTimeout.TotalSeconds:0} 秒），已中止在「{_stage}」阶段。";
            _audit.Log("poll-timeout", message, ok: false);
            var report = FailureReport(message);
            SetLast(report);
            return Summarize(report);
        }
        catch (Exception ex)
        {
            _audit.Log("poll-exception", $"{ex.GetType().Name}: {ex.Message}", ok: false);
            var report = FailureReport($"检查异常：{ex.Message}");
            SetLast(report);
            return Summarize(report);
        }
        finally
        {
            if (entered)
            {
                _stage = "空闲";
                lock (_statusGate) { _busy = false; }
                _syncGate.Release();
            }
        }
    }

    private static SyncReport FailureReport(string message)
    {
        var report = new SyncReport { Ok = false };
        report.Add(message);
        return report;
    }

    private void SetLast(SyncReport report)
    {
        lock (_statusGate)
        {
            var cfg = _configStore.Load();
            for (var i = 0; i < report.Notes.Count; i++)
                report.Notes[i] = RemotePublicData.Redact(report.Notes[i], cfg);
            _lastReport = report;
            _lastRunAt = DateTimeOffset.Now;
        }
    }

    private static string Summarize(SyncReport report)
        => RemotePublicData.SanitizeObject(new
        {
            ok = report.Ok,
            state = report.Ok ? "succeeded" : "failed",
            version = report.Version,
            etag = report.ETag,
            head = report.Head,
            needApply = report.NeedApply,
            localDirty = report.LocalDirty,
            failedCommands = report.FailedCommandCount,
            message = report.Notes.Count > 0 ? report.Notes[^1] : ""
        }).GetRawText();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_backgroundStarted) return Task.CompletedTask;
            var cfg = _configStore.Load();
            // 升级后第一件事：把历史基线键集对齐到当前作用域（幂等，需要时才落盘）。
            // 必须早于任何轮询/上传，否则首次轮询会把 1.0.0.44 留下的 core:* 基线当成「被删除」，
            // 既上传一份内容没变的候选，也可能让待审抑制失效导致云端覆盖本地。
            EnsureFingerprintScope(cfg.EnableCoreConfigSync);
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var token = _lifetime.Token;
            _backgroundStarted = true;
            // 循环即使处于停用状态也保持运行，启用开关后无需重启插件即可恢复。
            if (IsOperational(cfg))
                _ = Task.Run(() => SyncTickAsync(cfg, token, startup: true), CancellationToken.None);
            _ = Task.Run(() => RunPollLoopAsync(token), CancellationToken.None);
            _ = Task.Run(() => RunCommandLoopAsync(token), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _backgroundStarted = false;
            _audit.Log("start-exception", $"{ex.GetType().Name}: {ex.Message}", ok: false);
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
            _backgroundStarted = false;
            DisposeHttpClients();
        }
        catch { /* 忽略 */ }
        return Task.CompletedTask;
    }

    /// <summary>手动触发一次同步（Web 管理页 / CLI 可复用）。</summary>
    public async Task<SyncReport> SyncOnceAsync(RemoteConfig cfg, CancellationToken ct = default)
    {
        var report = new SyncReport { Operation = "sync" };
        if (!IsOperational(cfg))
        {
            report.Add("远程同步已停用（remote.disabled 或 enabled=false）");
            return report;
        }

        // 无冲突才覆盖：手动/后台同步都先确认本地没有未上报改动。
        // 基线与当前指纹都按「核心配置同步是否开启」裁剪，保证与上传集合同源；
        // 旧实现基线可能带 core:* 而上传不带，宿主一写 Settings.json 就永远算脏。
        var includeCore = cfg.EnableCoreConfigSync;
        EnsureFingerprintScope(includeCore);
        var localBaseline = ScopedBaseline(includeCore);
        var localBefore = RemoteLocalSnapshot.HashAll(_paths, includeCore);
        var contentHash = RemoteLocalSnapshot.CombineHash(localBefore);

        // review 模式：本机内容已在待审队列且服务端版本未变 → 绝不能拿旧快照覆盖本地，
        // 否则等于把刚上传的内容又抹掉（2026-12-02 12:13 就是这样丢了提示音与 ByBreak）。
        // 判定抽成 RemoteUploadDedup.SuppressesCloudApply，让「复用上传不破坏这条抑制」可测（审查 P2-1）。
        var (pendingHash, pendingVersion) = _state.LoadPendingUpload();
        if (RemoteUploadDedup.SuppressesCloudApply(
                pendingHash, contentHash, pendingVersion, _state.LoadServerVersion()))
        {
            report.Add("本机配置已在云端待审，等待管理页发布；本次不覆盖本地");
            report.Ok = true;
            _audit.Log("apply-skip-pending", $"pending={pendingHash[..8]}", ok: true);
            return report;
        }
        if (pendingHash.Length > 0)
        {
            _state.ClearPendingUpload();
            InvalidateContentHashCache();
        }

        // 空基线（首次安装）且本地已有配置：先上传候选再覆盖，绝不静默丢弃。
        // 2026-12-02 12:13 的覆盖事故就是空基线被当成「干净」导致的。
        if (localBaseline.Count == 0 && localBefore.Count > 0)
        {
            var saved = await UploadLocalAsync(cfg, "空基线：覆盖前保存本机配置", ct).ConfigureAwait(false);
            report.Add(saved.Message);
            _audit.Log("empty-baseline-backup", saved.Message, ok: saved.Ok);
            if (!saved.Ok)
            {
                report.Add("本机配置保存失败，已中止本次覆盖");
                report.Ok = false;
                return report;
            }
            if (saved.Pending)
            {
                report.Add("本机配置已进入待审队列，本次不覆盖；发布后会自动对齐");
                report.Ok = true;
                return report;
            }
        }

        var applied = new List<ApplyFileResult>();
        try
        {
            _stage = "下载清单";
            // 1) 下载（https + Bearer + 超时）
            string raw;
            string? headerSignature = null;
            var http = AcquireHttp(cfg);
            using (var resp = await http.SendAsync(
                serverUrl => BuildRequest(cfg, RemoteEndpoints.BuildManifestUrl(cfg, serverUrl)),
                ct).ConfigureAwait(false))
            {
                var url = resp.RequestMessage?.RequestUri?.ToString() ?? "";
                if (!resp.IsSuccessStatusCode)
                {
                    var hint = await DescribeHttpFailureAsync(resp, ct).ConfigureAwait(false);
                    report.Add($"下载失败：HTTP {(int)resp.StatusCode}{hint}");
                    _audit.Log("download-fail", $"{url} -> {(int)resp.StatusCode}", ok: false);
                    report.Ok = false;
                    return report;
                }

                if (resp.Headers.TryGetValues("X-ClassExland-Signature", out var values))
                    headerSignature = values.FirstOrDefault();

                raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }

            if (!SafeConfigWriter.IsValidJson(raw))
            {
                report.Add("下载内容不是合法 JSON，拒绝应用");
                _audit.Log("validate-fail", "清单不是合法 JSON", ok: false);
                report.Ok = false;
                return report;
            }

            var manifest = JsonSerializer.Deserialize<RemoteManifest>(raw) ?? new RemoteManifest();
            if (!IsOperational(cfg)) throw new OperationCanceledException("同步期间远程同步被停用");
            report.Version = manifest.Version;
            report.ETag = manifest.ETag;
            report.Head = manifest.Head;

            _stage = "校验签名与安全策略";
            // 2) 可选 HMAC-SHA256 签名校验。
            //    优先用响应头 X-ClassExland-Signature：它对响应原文直接签名，服务端用任何语言都好实现
            //    （PHP 的 hash_hmac 直接对上）；没有头时退回旧协议——对去掉 signature 字段后的清单计算。
            if (!string.IsNullOrEmpty(cfg.HmacSecret)
                && !VerifySignature(raw, headerSignature, manifest.Signature, cfg.HmacSecret))
            {
                report.Add("HMAC 签名校验失败，拒绝应用");
                _audit.Log("hmac-fail", $"version={manifest.Version}", ok: false);
                report.Ok = false;
                return report;
            }

            // 2.5) 白名单/黑名单安全策略：出现禁止键/文件/指令 ⇒ 整份拒绝，绝不部分应用。
            var policy = CoreConfigPolicy.Validate(manifest);
            if (!policy.Ok)
            {
                report.Add($"安全策略拒绝：{policy.Error}");
                _audit.Log("policy-reject", policy.Error, ok: false);
                report.Ok = false;
                return report;
            }

            // 3) 版本/etag 去重，避免重复应用
            var (lastVersion, lastETag) = _state.Load();
            var configurationChanged = !string.IsNullOrEmpty(manifest.Version)
                && (!string.Equals(manifest.Version, lastVersion, StringComparison.Ordinal)
                    || !string.Equals(manifest.ETag, lastETag, StringComparison.Ordinal));
            if (!string.IsNullOrEmpty(manifest.Version) &&
                manifest.Version == lastVersion && manifest.ETag == lastETag)
            {
                report.Add($"版本 {manifest.Version} 已应用，跳过");
                _audit.Log("duplicate", $"version={manifest.Version} etag={manifest.ETag}");
                report.Ok = true;
                return report;
            }

            _stage = "快照备份";
            // 4) 应用前快照备份（只备白名单文件；绝不递归配置目录，见 SafeConfigWriter 注释）
            var snapshot = _writer.BackupSnapshotFiles();
            report.Add($"同步前快照：{snapshot.Describe()}");
            _audit.Log("backup", $"snapshot files={snapshot.Files} bytes={snapshot.Bytes} skipped={snapshot.Skipped.Count}",
                ok: snapshot.Ok);
            if (snapshot.Skipped.Count > 0)
                _audit.Log("backup-skip", string.Join("；", snapshot.Skipped.Take(5)), ok: true);

            _stage = "逐文件合并";
            var coreLayoutChanged = false;
            var mergedFiles = 0;
            var conflictFiles = new List<string>();
            var remoteFiles = new Dictionary<string, string>(StringComparer.Ordinal);

            if (cfg.EnableSnapshotSync && manifest.Snapshot is not null)
            {
                foreach (var pair in manifest.Snapshot.PluginConfigs)
                {
                    ct.ThrowIfCancellationRequested();
                    var fileName = pair.Key;
                    if (!IsSafePluginConfigName(fileName)
                        || !RemoteLocalSnapshot.FileNames.Contains(fileName, StringComparer.Ordinal))
                    {
                        report.Add($"拒绝非法配置名：{fileName}");
                        _audit.Log("reject-file", fileName, ok: false);
                        continue;
                    }
                    remoteFiles[fileName] = pair.Value.GetRawText();
                }
            }

            // base = 上次同步时远端树的原文；没有时退化为「哈希未变则采用远端」。
            var baseFiles = _mergeBase.Load(_state.LoadHead());
            var baseHashes = _state.LoadLocalHashes();
            var localFiles = RemoteLocalSnapshot.ReadAll(_paths);
            var allNames = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var n in baseFiles.Keys) allNames.Add(n);
            foreach (var n in localFiles.Keys) allNames.Add(n);
            foreach (var n in remoteFiles.Keys) allNames.Add(n);

            foreach (var fileName in allNames)
            {
                ct.ThrowIfCancellationRequested();
                baseFiles.TryGetValue(fileName, out var baseText);
                localFiles.TryGetValue(fileName, out var localText);
                remoteFiles.TryGetValue(fileName, out var remoteText);
                var hasBaseHash = baseHashes.TryGetValue(fileName, out var baseHash);
                var localUnchanged = baseText is null && hasBaseHash
                    && localText is not null
                    && string.Equals(baseHash, RemoteFingerprint.Hash(fileName, localText), StringComparison.Ordinal);
                var remoteUnchanged = baseText is null && hasBaseHash
                    && remoteText is not null
                    && string.Equals(baseHash, RemoteFingerprint.Hash(fileName, remoteText), StringComparison.Ordinal);

                var decision = ConfigMergePolicy.Decide(
                    baseText, localText, remoteText, localUnchanged, remoteUnchanged);
                var path = _paths.Get(fileName);

                switch (decision.Decision)
                {
                    case ConfigMergeDecision.Noop:
                    case ConfigMergeDecision.KeepLocal:
                        break;

                    case ConfigMergeDecision.Conflict:
                        conflictFiles.Add(fileName);
                        if (remoteText is not null) SaveConflictRemote(manifest.Version, fileName, remoteText);
                        report.Add($"冲突 {fileName}: {decision.Description}（保留本地）");
                        _audit.Log("merge-conflict", $"{fileName}: {decision.Description}", ok: false);
                        break;

                    case ConfigMergeDecision.DeleteLocal:
                    {
                        var del = _writer.DeleteFile(path);
                        applied.Add(del);
                        report.Add($"删除 {fileName}: {del.Message}");
                        if (!del.Ok) throw new InvalidOperationException($"插件配置删除失败：{fileName} {del.Message}");
                        break;
                    }

                    case ConfigMergeDecision.ApplyRemote:
                    case ConfigMergeDecision.Merged:
                    {
                        var content = decision.MergedText ?? remoteText ?? "";
                        if (!ConfigDiffBackup.WriteBeforeOverwrite(
                                _paths.BackupDirectory, _audit, manifest.Version, path, content))
                            throw new InvalidOperationException($"插件配置 diff 备份失败：{fileName}");
                        var result = _writer.ApplyFile(path, content, validateJson: true);
                        applied.Add(result);
                        report.Add($"{(decision.Decision == ConfigMergeDecision.Merged ? "合并" : "应用")} {fileName}: {result.Message}");
                        if (!result.Ok) throw new InvalidOperationException($"插件配置写入失败：{fileName} {result.Message}");
                        if (decision.Decision == ConfigMergeDecision.Merged) mergedFiles++;
                        break;
                    }
                }
            }

            // base 永远是「这次远端树」：即使某些文件保留本地，下一次仍以远端为祖先比较。
            // 这里只写插件键：核心配置在下面才整份写入，且 LocalHashes 的语义是「远端基线」
            // 而不是本地现状，把本地哈希塞进去会让三方合并把远端当成未变。
            // 已知边界：开启核心同步时基线不含 core:*，应用后首轮会把核心配置当成新改动上传一次，
            // 属于「显式开启核心同步就应当上报一次」的可接受行为（两班均关闭该开关）。
            var remoteHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in remoteFiles) remoteHashes[pair.Key] = RemoteFingerprint.Hash(pair.Key, pair.Value);

            // 核心配置仍走原有路径（默认关闭）。
            if (cfg.EnableCoreConfigSync)
            {
                var core = _coreWriter.Apply(manifest.Snapshot?.Core, manifest.Version, ct);
                report.Add(core.Message);
                foreach (var f in core.RolledBackFiles) report.RolledBack.Add(f);
                if (!core.Ok) throw new InvalidOperationException(core.Message);
                if (core.HotApplied || core.Results.Any(r => r.Ok))
                    await RefreshCoreRuntimeAsync(ct).ConfigureAwait(false);
                coreLayoutChanged = core.HotApplied || core.ComponentLayoutsWritten;
            }

            // 核心配置写入失败会回滚本轮应用。版本和合并基线必须在核心写入成功后推进，
            // 否则下轮会把已回滚的版本当成已应用，不再重试。
            _mergeBase.Save(manifest.Head, remoteFiles);
            // 基线 = 应用完成后的本机语义指纹（含 core）：核心配置与插件配置走同一算法，
            // 避免「应用后首轮把 core 当成新改动上传一次」以及宿主回写运行时字段造成假脏。
            var appliedBaseline = includeCore
                ? RemoteLocalSnapshot.HashAll(_paths, includeCore)
                : remoteHashes;
            if (!_state.SaveApplied(manifest.Version, manifest.ETag, manifest.Head, appliedBaseline))
            {
                report.Add("配置已写入，但同步状态保存失败，下一轮会重试");
                _audit.Log("state-save-fail", $"version={manifest.Version}", ok: false);
                return report;
            }

            // 快照是直接写文件的，运行时内存里仍是旧值；预备铃必须在这里热生效。
            RefreshBellRuntime(applied);
            var layoutConfigChanged = applied.Any(a => a.Ok &&
                a.Path.EndsWith(ConfigFiles.Layout, StringComparison.OrdinalIgnoreCase));
            if (coreLayoutChanged || layoutConfigChanged)
                await ReloadLayoutRuntimeAsync(ct).ConfigureAwait(false);

            report.MergedFiles = mergedFiles;
            report.ConflictFiles = conflictFiles.Count;
            _state.ClearConflicts();

            if (conflictFiles.Count > 0)
            {
                report.Ok = false;
                report.Add($"有 {conflictFiles.Count} 个文件存在冲突，已保留本地并归档远端原文，等待人工处理");
                _state.MarkConflicts(manifest.Head, conflictFiles);
                _audit.Log("merge-conflicts", string.Join("、", conflictFiles), ok: false);
                _notifications.NotifySyncCompleted("merge-conflict", manifest.Version,
                    $"冲突文件：{string.Join("、", conflictFiles.Take(3))}", manifest.Head);
                return report;
            }

            report.Ok = true;

            // 合并后本机仍有相对远端的差异 → 作为候选上传（base = 远端 head）。
            // 按 JSON 语义比较：宿主改写转义/键顺序不算本机改动，否则会每次应用后都上传空 diff 待审。
            var localAfter = RemoteLocalSnapshot.ReadAll(_paths);
            var differs = remoteFiles.Any(p =>
                              !localAfter.TryGetValue(p.Key, out var localTextAfter) ||
                              !RemoteLocalSnapshot.SemanticallyEqual(p.Key, localTextAfter, p.Value))
                          || localAfter.Keys.Any(k => !remoteFiles.ContainsKey(k));
            if (differs)
            {
                _stage = "上传本机差异";
                var saved = await UploadLocalAsync(cfg, "同步后上传本机差异", ct).ConfigureAwait(false);
                report.Add(saved.Message);
                if (!saved.Ok) report.Ok = false;
                if (saved.Pending) report.Add("本机差异已进入云端待审");
            }

            // 核心布局刷新与配置热重载均早于命令队列，避免旧配置/异步刷新覆盖随后的手动目标。
            _stage = "执行远程指令";
            // 7) 指令队列（经 ICommandDispatcher，与 CLI 共用命令层）
            if (cfg.EnableCommandQueue)
            {
                await ExecuteCommandsAsync(manifest.Commands, cfg, report, ct).ConfigureAwait(false);
            }

            _stage = "记录同步结果";
            report.Ok = report.Ok && report.FailedCommandCount == 0;
            _audit.Log("applied",
                $"version={manifest.Version} etag={manifest.ETag} merged={mergedFiles} conflicts={conflictFiles.Count}",
                ok: report.Ok);
            if (report.Ok)
                _notifications.NotifySyncCompleted("apply-ok", manifest.Version, null, manifest.Head);
            return report;
        }
        catch (Exception ex)
        {
            // 下载/校验/写入任一环节失败 → 整批回滚插件配置。
            var rolled = _writer.RollbackAll(applied);
            report.Ok = false;
            report.Add($"同步失败并回滚：{ex.GetType().Name}: {ex.Message}（回滚{(rolled ? "完成" : "部分失败")}）");
            _audit.Log("rollback", report.Notes.Last(), ok: false);
            return report;
        }
    }

    /// <summary>只拉取清单并检查版本/etag，不应用任何配置（供 remote.poll 命令使用）。</summary>
    public async Task<SyncReport> PollAsync(RemoteConfig cfg, CancellationToken ct = default)
    {
        var report = new SyncReport { Operation = "poll" };
        if (!IsOperational(cfg))
        {
            report.Add("远程同步已停用（remote.disabled 或 enabled=false）");
            return report;
        }

        try
        {
            string raw;
            string? headerSignature = null;
            var http = AcquireHttp(cfg);
            using (var resp = await http.SendAsync(
                serverUrl => BuildRequest(cfg, RemoteEndpoints.BuildManifestUrl(cfg, serverUrl)),
                ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    var hint = await DescribeHttpFailureAsync(resp, ct).ConfigureAwait(false);
                    report.Add($"拉取清单失败：HTTP {(int)resp.StatusCode}{hint}");
                    _audit.Log("poll-fail", $"{(int)resp.StatusCode}", ok: false);
                    report.Ok = false;
                    return report;
                }

                if (resp.Headers.TryGetValues("X-ClassExland-Signature", out var values))
                    headerSignature = values.FirstOrDefault();

                raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }

            if (!SafeConfigWriter.IsValidJson(raw))
            {
                report.Add("清单不是合法 JSON");
                report.Ok = false;
                return report;
            }

            var manifest = JsonSerializer.Deserialize<RemoteManifest>(raw) ?? new RemoteManifest();
            report.Version = manifest.Version;
            report.ETag = manifest.ETag;
            report.Head = manifest.Head;

            if (!string.IsNullOrEmpty(cfg.HmacSecret)
                && !VerifySignature(raw, headerSignature, manifest.Signature, cfg.HmacSecret))
            {
                report.Add("HMAC 签名校验失败");
                _audit.Log("poll-hmac-fail", manifest.Version, ok: false);
                report.Ok = false;
                return report;
            }

            var (lastVersion, lastETag) = _state.Load();
            var upToDate = !string.IsNullOrEmpty(manifest.Version)
                           && manifest.Version == lastVersion && manifest.ETag == lastETag;
            report.Ok = true;
            report.NeedApply = !upToDate;
            _state.SavePolled(manifest.Version, manifest.ETag, manifest.Head);
            // 基线先对齐当前作用域，再算脏：顺序反了会在升级后首次轮询时报出一串假的「删除」。
            EnsureFingerprintScope(cfg.EnableCoreConfigSync);
            var localHashes = RemoteLocalSnapshot.HashAll(_paths, cfg.EnableCoreConfigSync);
            report.LocalDirty = RemoteLocalSnapshot.IsLocalDirty(
                ScopedBaseline(cfg.EnableCoreConfigSync), localHashes);
            report.Add(upToDate
                ? $"已是最新版本 {manifest.Version}"
                : $"发现新版本 {manifest.Version}（本地 {lastVersion}），可执行 remote.sync");
            _audit.Log("poll", report.Notes[0]);
            return report;
        }
        catch (Exception ex)
        {
            report.Ok = false;
            report.Add($"拉取清单异常：{ex.GetType().Name}: {ex.Message}");
            _audit.Log("poll-exception", ex.Message, ok: false);
            return report;
        }
    }

    /// <summary>一键停用：写入 remote.disabled 并在内存中生效。</summary>
    public bool Disable()
    {
        try
        {
            var cfg = _configStore.Load();
            cfg.Enabled = false;
            if (!_configStore.Save(cfg)) return false;
            File.WriteAllText(_paths.Get("remote.disabled"), DateTimeOffset.Now.ToString("o"));
            _audit.Log("disable", "已通过开关停用远程同步");
            return true;
        }
        catch (Exception ex)
        {
            _audit.Log("disable-fail", RemotePublicData.Redact(ex.Message), ok: false);
            return false;
        }
    }

    /// <summary>重新启用：同时删除停用标记并恢复配置开关。</summary>
    public bool Enable()
    {
        try
        {
            var cfg = _configStore.Load();
            cfg.Enabled = true;
            if (!_configStore.Save(cfg)) return false;
            var marker = _paths.Get("remote.disabled");
            if (File.Exists(marker)) File.Delete(marker);
            _audit.Log("enable", "已重新启用远程同步");
            return true;
        }
        catch (Exception ex)
        {
            _audit.Log("enable-fail", RemotePublicData.Redact(ex.Message), ok: false);
            return false;
        }
    }

    private async Task ReloadLayoutRuntimeAsync(CancellationToken ct)
    {
        try
        {
            var layout = _services.GetService(typeof(ILayoutReloadService)) as ILayoutReloadService;
            if (layout is null)
            {
                _audit.Log("layout-reload-skip", "LayoutModule 未注册，跳过布局热重载", ok: false);
                return;
            }
            await layout.ReloadAndReapplyAsync(ct).ConfigureAwait(false);
            _audit.Log("layout-reload", "配置已重载并重应用当前布局目标");
        }
        catch (Exception ex)
        {
            // 热重载失败不能使整批远程同步失败，更不能冒泡导致插件被禁用。
            _audit.Log("layout-reload-fail", $"{ex.GetType().Name}: {ex.Message}", ok: false);
        }
    }

    /// <summary>冲突时把远端原文存到 Backups/conflicts，本地保持不动，等待人工处理。</summary>
    private void SaveConflictRemote(string version, string fileName, string remoteText)
    {
        try
        {
            var dir = Path.Combine(_paths.BackupDirectory, "conflicts");
            Directory.CreateDirectory(dir);
            var stamp = string.IsNullOrWhiteSpace(version)
                ? DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss")
                : version;
            var safe = string.Concat(fileName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var path = Path.Combine(dir, $"{stamp}-{safe}.remote.json");
            File.WriteAllText(path, remoteText, new UTF8Encoding(false));
            _audit.Log("conflict-saved", $"{fileName} -> {path}", ok: true);
        }
        catch (Exception ex)
        {
            _audit.Log("conflict-save-fail", ex.Message, ok: false);
        }
    }

    /// <summary>
    /// 快照写完后让预备铃模块重新读配置：重载内存 → 把每节课的值同步进档案附加设置 → 时间轴重算。
    /// 只在确实写了 bell.json / bell-options.json 时执行，其他快照不打扰时间轴。
    /// </summary>
    private void RefreshBellRuntime(IReadOnlyList<ApplyFileResult> applied)
    {
        try
        {
            var touched = applied.Any(a =>
                a.Ok && (a.Path.EndsWith(ConfigFiles.Bell, StringComparison.OrdinalIgnoreCase) ||
                         a.Path.EndsWith("bell-options.json", StringComparison.OrdinalIgnoreCase)));
            if (!touched) return;

            var settings = _services.GetService(typeof(Features.Bell.BellSettings)) as Features.Bell.BellSettings;
            settings?.Reload();
            var writer = _services.GetService(typeof(Features.Bell.BellProfileWriter)) as Features.Bell.BellProfileWriter;
            writer?.ApplySlotPreps();
            var timeline = _services.GetService(typeof(Features.Bell.BellTimelineService)) as Features.Bell.BellTimelineService;
            timeline?.InvalidateSchedule();
            _audit.Log("bell-refresh", "远程快照已写入，预备铃配置已热重载", ok: true);
        }
        catch (Exception ex)
        {
            _audit.Log("bell-refresh-fail", ex.Message, ok: false);
        }
    }

    /// <summary>
    /// C7：核心配置落盘后通知宿主重载内存。方法名与参数由
    /// tools/probe_host_metadata.py 只读解析宿主 2.1.0.1 元数据确认，
    /// 全部是 public 无参实例方法；解析不到就写审计说明「需重启宿主」，绝不臆造 API。
    /// </summary>
    private async Task RefreshCoreRuntimeAsync(CancellationToken ct)
    {
        await TryInvokeHostReloadAsync("ClassIsland.Services.SettingsService", "LoadSettingsAsync", "settings-reload", ct).ConfigureAwait(false);
        await TryInvokeHostReloadAsync("ClassIsland.Services.ProfileService", "LoadProfileAsync", "profile-reload", ct).ConfigureAwait(false);
        await TryInvokeHostReloadAsync("ClassIsland.Services.ComponentsService", "RefreshConfigs", "components-refresh", ct).ConfigureAwait(false);
        await TryInvokeHostReloadAsync("ClassIsland.Services.AutomationService", "RefreshConfigs", "automation-refresh", ct).ConfigureAwait(false);
    }

    private async Task TryInvokeHostReloadAsync(string typeFullName, string methodName, string label, CancellationToken ct)
    {
        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(SafeGetTypes)
                .FirstOrDefault(t => string.Equals(t.FullName, typeFullName, StringComparison.Ordinal));
            if (type is null)
            {
                _audit.Log(label + "-skip", $"宿主未加载 {typeFullName}；配置已写入磁盘，需重启宿主生效");
                return;
            }

            var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance,
                binder: null, types: Type.EmptyTypes, modifiers: null);
            if (method is null)
            {
                _audit.Log(label + "-skip", $"{typeFullName}.{methodName}() 不存在；需重启宿主生效");
                return;
            }

            var service = HostServiceResolver.TryGet(type);
            if (service is null)
            {
                _audit.Log(label + "-skip", $"宿主未注册 {typeFullName}；需重启宿主生效");
                return;
            }

            var result = method.Invoke(service, null);
            if (result is Task task)
            {
                await task.WaitAsync(ct).ConfigureAwait(false);
                _audit.Log(label, "宿主已重载");
            }
            else
            {
                _audit.Log(label, "已调用宿主重载方法");
            }
        }
        catch (Exception ex)
        {
            _audit.Log(label + "-fail", $"{ex.GetType().Name}: {ex.Message}；需重启宿主生效", ok: false);
        }
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t is not null).Cast<Type>(); }
        catch { return Array.Empty<Type>(); }
    }

    private static HttpRequestMessage BuildRequest(RemoteConfig cfg, string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.BearerToken);

        var version = typeof(RemoteSyncModule).Assembly.GetName().Version?.ToString();
        if (!string.IsNullOrEmpty(version))
            req.Headers.TryAddWithoutValidation("X-ClassExland-Version", version);

        return req;
    }

    /// <summary>
    /// 拉取服务器上登记的设备名（只含名字、备注、版本与最近拉取时间，不含任何配置内容）。
    /// 设置页的「选择设备」下拉用它，省得手打中文名字打错。
    /// </summary>
    public async Task<(bool Ok, string Message, IReadOnlyList<RemoteDeviceInfo> Devices)> FetchDevicesAsync(
        RemoteConfig cfg, CancellationToken ct = default)
    {
        if (!IsOperational(cfg))
            return (false, "远程同步已停用（remote.disabled 或 enabled=false）", Array.Empty<RemoteDeviceInfo>());

        try
        {
            var http = AcquireHttp(cfg);
            using var resp = await http.SendAsync(
                serverUrl => BuildRequest(cfg, RemoteEndpoints.BuildManifestUrl(cfg, serverUrl, listDevices: true)),
                ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                var hint = await DescribeHttpFailureAsync(resp, ct).ConfigureAwait(false);
                _audit.Log("device-list", $"HTTP {(int)resp.StatusCode}", ok: false);
                return (false, $"读取设备列表失败：HTTP {(int)resp.StatusCode}{hint}", Array.Empty<RemoteDeviceInfo>());
            }

            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("devices", out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                return (false, "服务器没有返回设备列表（远程站版本可能较旧，可手动填写设备名称）。",
                    Array.Empty<RemoteDeviceInfo>());
            }

            var list = new List<RemoteDeviceInfo>();
            foreach (var el in arr.EnumerateArray())
            {
                var name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                list.Add(new RemoteDeviceInfo(
                    name!,
                    el.TryGetProperty("note", out var note) ? note.GetString() ?? "" : "",
                    el.TryGetProperty("version", out var ver) ? ver.GetString() ?? "" : "",
                    el.TryGetProperty("last_seen", out var seen) ? seen.GetString() ?? "" : ""));
            }

            _audit.Log("device-list", $"{list.Count} 台", ok: true);
            return (true, list.Count == 0 ? "服务器上还没有登记任何设备。" : $"服务器上有 {list.Count} 台设备。", list);
        }
        catch (Exception ex)
        {
            _audit.Log("device-list", $"{ex.GetType().Name}: {ex.Message}", ok: false);
            return (false, $"读取设备列表失败：{ex.Message}", Array.Empty<RemoteDeviceInfo>());
        }
    }

    /// <summary>
    /// 把服务端的错误码翻成人话。最常见的两种是多设备服务器没指定设备名、以及设备名写错，
    /// 服务端会在 body 里列出可选设备，这里一并显示出来。
    /// </summary>
    private static async Task<string> DescribeHttpFailureAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if ((int)resp.StatusCode is not (400 or 401 or 403 or 404 or 409 or 429 or 503)) return "";

        try
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (body.Length > 400) body = body[..400];

            using var doc = JsonDocument.Parse(body);
            var error = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null;

            var devices = "";
            if (doc.RootElement.TryGetProperty("devices", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                devices = string.Join("、", list.EnumerateArray()
                    .Select(x => x.GetString())
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            return error switch
            {
                "unauthorized" => "（访问令牌不对）",
                "device_required" => devices.Length > 0
                    ? $"（服务器上有多个设备，请在「设备名称」里选一个：{devices}）"
                    : "（服务器还没建任何设备）",
                "unknown_device" => devices.Length > 0
                    ? $"（设备名不存在，可选：{devices}）"
                    : "（设备名不存在）",
                "conflict" => "（本地与服务器版本分叉，上传已进入服务器待审队列）",
                "too_many_devices" => "（服务器设备数已达上限）",
                "station_storage_error" => "（服务器数据文件不可读，请让管理员检查权限）",
                null => "",
                _ => $"（{error}）"
            };
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// 校验服务端签名。两种协议：
    ///  1. 响应头 <c>X-ClassExland-Signature</c>：hex(hmac_sha256(secret, 响应原文))，跨语言最容易对齐；
    ///  2. 兼容旧协议：清单里的 <c>signature</c> 字段，对去掉该字段后的紧凑 JSON 计算。
    /// </summary>
    private static bool VerifySignature(string raw, string? headerSignature, string bodySignature, string secret)
    {
        if (!string.IsNullOrWhiteSpace(headerSignature))
            return FixedTimeEquals(ComputeHmac(raw, secret), headerSignature);

        if (!string.IsNullOrWhiteSpace(bodySignature))
            return FixedTimeEquals(ComputeHmac(StripSignature(raw), secret), bodySignature);

        return false;
    }

    private static bool FixedTimeEquals(string expected, string actual)
    {
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected.ToUpperInvariant()),
                Encoding.UTF8.GetBytes(actual.Trim().ToUpperInvariant()));
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeHmac(string rawBody, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(rawBody)));
    }

    /// <summary>
    /// 去掉顶层 signature 字段后的紧凑 JSON。签名必须能由服务端在"不含 signature"时算出，
    /// 否则对整包求 HMAC 会因签名包含自身而永远不成立。
    /// </summary>
    private static string StripSignature(string raw)
    {
        try
        {
            if (JsonNode.Parse(raw) is not JsonObject obj) return raw;
            obj.Remove("signature");
            return obj.ToJsonString();
        }
        catch
        {
            return raw;
        }
    }

    private static bool IsSafePluginConfigName(string fileName)
        => !string.IsNullOrWhiteSpace(fileName)
           && fileName == Path.GetFileName(fileName)
           && fileName.IndexOf("..", StringComparison.Ordinal) < 0
           && Path.GetExtension(fileName).Equals(".json", StringComparison.OrdinalIgnoreCase)
           // 禁止远程快照改写同步自身的配置与状态，避免被远程关闭或改向。
           && !fileName.Equals(ConfigFiles.Remote, StringComparison.OrdinalIgnoreCase)
           && !fileName.Equals("remote-state.json", StringComparison.OrdinalIgnoreCase)
           && !fileName.Equals("remote.disabled", StringComparison.OrdinalIgnoreCase);
}
