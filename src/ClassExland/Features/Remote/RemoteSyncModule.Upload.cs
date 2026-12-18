using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Bridge;

namespace ClassExland.Features.Remote;

/// <summary>
/// 双向同步的「上行」半边与周期轮询。
///
/// 每个轮询周期：
///   1. 拉清单看服务端有没有新版本；只有「本地干净」时才走 SyncOnceAsync（下载、校验、备份、应用、指令）；
///   2. 比对本地六个插件配置 + 核心配置的 SHA-256 与上次同步指纹 → 有变化就先即时备份再 POST 上传；
///   3. 服务端用 base=head 判断是否快进；分叉时不覆盖当前快照，进待审队列由服务器裁决。
///
/// 关键点：无冲突才覆盖。本地相对基线变脏时跳过服务端版本，先备份+上传，绝不把本地改动冲掉；
/// 应用后重新计算指纹，避免把自己刚收到的内容又传回去（回声循环）。
/// </summary>
public sealed partial class RemoteSyncModule
{
    /// <summary>CLI / 设置页手动上传（反射契约：零参数，返回可解析文本）。</summary>
    public async Task<string> UploadNowAsync()
    {
        var entered = false;
        using var timeout = new CancellationTokenSource(ManualUploadTimeout);
        try
        {
            if (!await _syncGate.WaitAsync(ManualUploadTimeout, timeout.Token).ConfigureAwait(false))
                return JsonSerializer.Serialize(new { ok = false, conflict = false, head = "", message = "上一次同步仍在进行，本次上传已取消。" });
            entered = true;
            lock (_statusGate) { _busy = true; }
            _stage = "上传本机配置";
            var cfg = _configStore.Load();
            if (!IsOperational(cfg))
            {
                var disabled = new UploadResult { Message = "远程同步已停用（remote.disabled 或 enabled=false）" };
                var disabledReport = new SyncReport { Ok = false };
                disabledReport.Add(disabled.Message);
                SetLast(disabledReport);
                return JsonSerializer.Serialize(new { ok = false, conflict = false, head = "", message = disabled.Message });
            }
            var result = await UploadLocalAsync(cfg, "手动上传", timeout.Token, force: true).ConfigureAwait(false);
            var report = new SyncReport { Ok = result.Ok, Operation = "upload" };
            report.Add(result.Message);
            SetLast(report);
            return RemotePublicData.SanitizeObject(new
            {
                ok = result.Ok,
                conflict = result.Conflict,
                head = result.Head,
                version = result.Version,
                uploadedAt = result.UploadedAt,
                message = result.Message
            }).GetRawText();
        }
        catch (Exception ex)
        {
            _audit.Log("upload-exception", $"{ex.GetType().Name}: {ex.Message}", ok: false);
            var report = new SyncReport { Ok = false };
            report.Add($"上传异常：{ex.Message}");
            SetLast(report);
            return RemotePublicData.SanitizeObject(new { ok = false, conflict = false, head = "", message = report.Notes[0] }).GetRawText();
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

    /// <summary>后台周期轮询；配置每次重新读，改了间隔不用重启宿主。</summary>
    private async Task RunPollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var cfg = _configStore.Load();
            var seconds = cfg.PollIntervalSeconds is < 15 or > 3600 ? 60 : cfg.PollIntervalSeconds;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            cfg = _configStore.Load();
            if (!IsOperational(cfg)) continue;
            await SyncTickAsync(cfg, ct).ConfigureAwait(false);
        }
    }

    /// <summary>串行执行启动同步或周期检查，并向状态组件报告结果。</summary>
    private async Task SyncTickAsync(RemoteConfig cfg, CancellationToken ct, bool startup = false)
    {
        var entered = false;
        try
        {
            // 与手动同步/上传互斥。抢不到就跳过这一轮，不排队堆积（下一轮 60 秒后再来）。
            if (!await _syncGate.WaitAsync(TimeSpan.Zero, ct).ConfigureAwait(false))
            {
                _audit.Log("tick-skip", "上一次同步仍在进行，跳过本轮自动检查", ok: true);
                return;
            }
            entered = true;
            if (startup)
            {
                _stage = "启动同步";
                var report = await SyncOnceAsync(cfg, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                SetLast(report);
                return;
            }

            // 后台轮询不再置 _busy：它每 60 秒占约 2 秒，会让课表右侧每分钟闪一次「同步中」。
            // 界面「同步中」只保留给用户主动触发的同步/检查/上传；本轮进展看审计日志。
            _stage = "自动检查";
            EnsureFingerprintScope(cfg.EnableCoreConfigSync);

            var poll = await PollAsync(cfg, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!poll.Ok)
            {
                // 清单读取或校验失败时，保留原始错误，本轮不再尝试上传或应用。
                SetLast(poll);
                return;
            }

            // 服务端有新提交：交给 SyncOnceAsync 做逐文件三方合并；
            // 本地残留差异由它在上传阶段处理，不再整份预上传。
            if (poll.NeedApply)
            {
                var applied = await SyncOnceAsync(cfg, ct).ConfigureAwait(false);
                poll.Add(applied.Notes.Count > 0 ? applied.Notes[^1] : "已同步服务端版本");
                poll.MergedFiles = applied.MergedFiles;
                poll.ConflictFiles = applied.ConflictFiles;
                poll.Ok = applied.Ok;
                // 对齐成功后必须清掉本轮的「有新版本」：否则状态组件会在下一轮（60 秒）之前
                // 一直显示 UpdateAvailable，看起来像同步没生效。被待审抑制拦下时保持原样——
                // 那种情况下云端版本确实还没落地。
                if (applied.Ok && !applied.NeedApply && applied.Version.Length > 0)
                {
                    poll.NeedApply = false;
                    poll.Version = applied.Version;
                    poll.ETag = applied.ETag;
                    poll.Head = applied.Head;
                    poll.LocalDirty = false;
                }
            }
            else if (_state.HasPendingConflicts())
            {
                // 用户手工把冲突文件改回与远端基线一致时，自动解除冲突标记。
                var pluginBaseline = ScopedBaseline(cfg.EnableCoreConfigSync)
                    .Where(p => RemoteLocalSnapshot.FileNames.Contains(p.Key, StringComparer.Ordinal))
                    .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                var pluginLocal = RemoteLocalSnapshot.HashDirectory(_paths.ConfigDirectory);
                if (!RemoteLocalSnapshot.IsLocalDirty(pluginBaseline, pluginLocal))
                {
                    _state.ClearConflicts();
                    _audit.Log("merge-conflict-cleared", "本地已与远端基线一致", ok: true);
                }
            }
            else if (cfg.AutoUpload)
            {
                // 没有新版本，但本机有改动：上传候选（节流在上传函数里）。
                // 有未处理冲突时禁止自动上传：否则会用本地覆盖远端，等于替用户选了边。
                var baseline = ScopedBaseline(cfg.EnableCoreConfigSync);
                var hashes = RemoteLocalSnapshot.HashAll(_paths, cfg.EnableCoreConfigSync);
                if (RemoteLocalSnapshot.IsLocalDirty(baseline, hashes))
                {
                    var summary = RemoteLocalSnapshot.DescribeChanges(baseline, hashes);
                    var uploaded = await UploadLocalAsync(cfg, "自动上传：" + summary, ct).ConfigureAwait(false);
                    poll.LocalDirty = !uploaded.Ok;
                    poll.Add(uploaded.Message);
                    if (uploaded.Conflict) poll.Ok = false;
                }
            }

            ct.ThrowIfCancellationRequested();
            SetLast(poll);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 宿主正在停止。
        }
        catch (Exception ex)
        {
            var detail = RemotePublicData.Redact($"「{_stage}」异常：{ex.GetType().Name}: {ex.Message}", cfg);
            _audit.Log("tick-exception", detail, ok: false);
            SetLast(FailureReport(detail));
        }
        finally
        {
            if (entered)
            {
                _stage = "空闲";
                _syncGate.Release();
            }
        }
    }

    /// <summary>把本机现有配置原文整体上传到服务端（服务端负责 diff 与版本管理）。</summary>
    public async Task<UploadResult> UploadLocalAsync(RemoteConfig cfg, string message, CancellationToken ct = default,
        bool force = false)
    {
        var result = new UploadResult();
        if (!IsOperational(cfg))
        {
            result.Message = "远程同步已停用（remote.disabled 或 enabled=false），未上传";
            _audit.Log("upload-skip", result.Message, ok: false);
            return result;
        }

        var files = RemoteLocalSnapshot.ReadAll(_paths);
        EnsureFingerprintScope(cfg.EnableCoreConfigSync);
        // 核心配置同步关闭时绝不收集：ClassIsland 的 Settings.json 里有 UpdateArtifactHash
        // 这类禁止键，把它带进来会让每次上传都被策略整份拒绝（1.0.0.25 现场：每分钟一次失败）。
        var dataDirectory = new CorePaths(_paths).DataDirectory;
        var coreFiles = cfg.EnableCoreConfigSync
            ? RemoteLocalSnapshot.ReadCore(dataDirectory)
            : new Dictionary<string, RemoteLocalSnapshot.CoreFileData>(StringComparer.Ordinal);
        if (files.Count == 0)
        {
            result.Message = "本机还没有可上传的插件配置";
            return result;
        }

        // C2：上传方向的敏感键过滤。命中即整份拒绝，绝不把 Settings.json 里的 token 上传。
        coreFiles.TryGetValue(RemoteLocalSnapshot.CoreSettingsKey, out var settingsEntry);
        var settingsText = settingsEntry?.Text ?? "";
        var settingsHash = settingsEntry?.Hash ?? "";
        var otherCoreTexts = coreFiles
            .Where(p => !string.Equals(p.Key, RemoteLocalSnapshot.CoreSettingsKey, StringComparison.Ordinal))
            .Select(p => p.Value.Text);
        var policy = CoreConfigPolicy.ValidateOutgoingCore(settingsText, otherCoreTexts);
        if (!policy.Ok)
        {
            result.Message = policy.Error;
            _audit.Log("upload-policy-reject", policy.Error, ok: false);
            return result;
        }

        // 指纹与上传集合同作用域：核心配置没开时不把 core:* 记进基线，
        // 否则下一轮「基线 11 键 / 当前 7 键」永远算脏（本次修复的根因）。
        var hashes = RemoteLocalSnapshot.HashAll(_paths, cfg.EnableCoreConfigSync);
        var contentHash = RemoteLocalSnapshot.CombineHash(hashes);

        // review 模式下上传不推进服务端版本，轮询只与最新云端版本 diff：
        // 光靠 5 分钟时间窗，过期后同一份内容会再次 POST 并再次通知，
        // 表现就是「一直显示本地上传待审」。命中待审指纹时永久抑制，直到内容变化或手动上传。
        var (pendingHash, pendingVersion) = _state.LoadPendingUpload();
        var (attemptHash, attemptAt) = _state.LoadUploadAttempt();
        var skip = RemoteUploadDedup.Decide(
            contentHash,
            _state.LoadUploadedHash(), _state.LoadLastUploadAt(),
            attemptHash, attemptAt,
            pendingHash, force, DateTimeOffset.Now, UploadThrottle);
        switch (skip)
        {
            case UploadSkipReason.AlreadyPending:
                result.Ok = true;
                result.Pending = true;
                result.Version = string.IsNullOrEmpty(pendingVersion)
                    ? _state.LoadLastUploadedVersion() : pendingVersion;
                result.Head = _state.LoadHead();
                result.Message = "同内容已在云端待审，等待发布；本次不重复上传";
                _audit.Log("upload-pending-dedup", $"{message} -> {RemoteNoticeDedup.Short(contentHash)}", ok: true);
                return result;
            case UploadSkipReason.UploadedThrottled:
                result.Ok = true;
                result.Version = _state.LoadLastUploadedVersion();
                result.Message = $"与上次上传内容一致，{UploadThrottle.TotalMinutes:0} 分钟内不重复上传";
                _audit.Log("upload-throttle", $"{message} -> 内容未变", ok: true);
                return result;
            case UploadSkipReason.AttemptThrottled:
                result.Message = $"上次上传未成功，{UploadThrottle.TotalMinutes:0} 分钟内不重试";
                _audit.Log("upload-retry-throttle", RemoteNoticeDedup.Short(contentHash), ok: false);
                return result;
        }
        _state.MarkUploadAttempt(contentHash);

        // 只在真正要上传时备份一次本地变更；之前放在轮询循环里，
        // 上传失败时每分钟都会重新备份一遍。
        try
        {
            var backed = ConfigDiffBackup.BackupChanges(
                _paths.BackupDirectory, RemoteLocalSnapshot.AllLocalPaths(_paths, true));
            if (backed.Count > 0)
                _audit.Log("changes-backup", $"备份 {backed.Count} 个文件", ok: true);
        }
        catch (Exception ex)
        {
            _audit.Log("changes-backup-fail", ex.Message, ok: false);
        }

        try
        {
            // core 与 manifest 同结构：settingsJson/settingsBaseHash + profiles + layouts。
            // 原文直接放进字符串，不重新序列化，保住宿主的 PascalCase 与空白。
            object? core = null;
            if (coreFiles.Count > 0)
            {
                var profiles = new Dictionary<string, object>(StringComparer.Ordinal);
                var layouts = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var pair in coreFiles)
                {
                    var entry = new { json = pair.Value.Text, baseHash = pair.Value.Hash };
                    if (pair.Key.StartsWith(RemoteLocalSnapshot.CoreProfilesPrefix, StringComparison.Ordinal))
                        profiles[pair.Key[RemoteLocalSnapshot.CoreProfilesPrefix.Length..]] = entry;
                    else if (pair.Key.StartsWith(RemoteLocalSnapshot.CoreLayoutsPrefix, StringComparison.Ordinal))
                        layouts[pair.Key[RemoteLocalSnapshot.CoreLayoutsPrefix.Length..]] = entry;
                }
                core = new
                {
                    settingsJson = settingsText,
                    settingsBaseHash = settingsHash,
                    profiles,
                    layouts
                };
            }

            var body = JsonSerializer.Serialize(new
            {
                @base = _state.LoadHead(),
                device = cfg.DeviceName,
                message = message,
                files = files,
                core = core
            });

            using var http = new RemoteHttpClient(cfg);
            if (!IsOperational(cfg))
            {
                result.Message = "远程同步已停用，未上传";
                return result;
            }
            using var resp = await http.SendAsync(serverUrl =>
            {
                var url = RemoteEndpoints.BuildUploadUrl(cfg, serverUrl);
                var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.BearerToken);
                if (!string.IsNullOrEmpty(cfg.HmacSecret))
                    req.Headers.TryAddWithoutValidation("X-ClassExland-Signature", ComputeHmac(body, cfg.HmacSecret));
                var version = typeof(RemoteSyncModule).Assembly.GetName().Version?.ToString();
                if (!string.IsNullOrEmpty(version))
                    req.Headers.TryAddWithoutValidation("X-ClassExland-Version", version);
                return req;
            }, ct, allowFailover: false).ConfigureAwait(false);
            var url = resp.RequestMessage?.RequestUri?.ToString() ?? "";
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            // review 模式：服务端收下内容但不推进版本，等管理页发布。
            if ((int)resp.StatusCode == 202)
            {
                string pendingId = "", detail = "", responseVersion = "", pendingHead = "";
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.TryGetProperty("pendingId", out var p)) pendingId = p.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("message", out var m)) detail = m.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("version", out var v)) responseVersion = v.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("head", out var h)) pendingHead = h.GetString() ?? "";
                }
                catch { /* 非 JSON 时用通用文案 */ }

                // 二次去重：服务端把本次上传合进了同一条待审记录（pendingId 未变），
                // 说明云端内容没有新信息。此时不刷新基线时间、不再通知，但要把本次指纹写回本地
                // 基线与待审记录（否则下一轮照样判脏，见下面 reused 分支）；
                // 响应里的 version/head 是服务端当时的值、本机并未应用，一律不写进状态（审查 P2-1）。
                // 否则「上传成功/待审」会在每分钟轮询下反复刷出来（19 班待审队列 11 条、
                // 最新一条 changedFiles 为空就是这个形状）。上传前的 AlreadyPending 挡不住，
                // 因为它只比内容指纹，而本地状态此前没记住服务端的 pendingId。
                var reused = RemoteUploadDedup.ReusedPendingRecord(_state.LoadPendingUploadId(), pendingId);

                result.Ok = true;
                result.Pending = true;
                result.PendingId = pendingId;
                result.Version = responseVersion;
                result.Head = string.IsNullOrEmpty(pendingHead) ? _state.LoadHead() : pendingHead;
                if (reused)
                {
                    result.Message = string.IsNullOrEmpty(detail)
                        ? "云端待审队列未变化（复用同一条候选），本次不刷新状态"
                        : detail;
                    // 只 return 是不够的（审查 P2-3）：本地基线还停在旧指纹上，下一轮照样判脏，
                    // 5 分钟重试冷却一过就再 POST、再被服务端复用——正是要消灭的那类重复上传。
                    // 这里只把本次指纹写回基线与待审记录；responseVersion / result.Head 是服务端
                    // 当前值、本机并未应用，不能写进状态（审查 P2-1），也不刷新成功时间、不发通知。
                    _state.SaveReusedPending(pendingId, hashes, contentHash);
                    _audit.Log("upload-pending-reuse",
                        $"{message} pending={pendingId} baseline={RemoteNoticeDedup.Short(contentHash)}", ok: true);
                    return result;
                }

                result.UploadedAt = DateTimeOffset.Now;
                result.Message = string.IsNullOrEmpty(detail)
                    ? "已上传，正在等待云端审阅发布"
                    : detail;
                _state.SaveUploaded(result.Head, result.Version, hashes, contentHash);
                _state.ClearPendingUpload();
                _state.MarkPendingUpload(contentHash, result.Version, pendingId);
                _audit.Log("upload-pending", $"{message} pending={pendingId}", ok: true);
                _notifications.NotifySyncCompleted("upload-pending", result.Version, null, contentHash);
                return result;
            }

            if ((int)resp.StatusCode == 409)
            {
                string detail = "";
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.TryGetProperty("message", out var m)) detail = m.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("head", out var h)) result.Head = h.GetString() ?? "";
                }
                catch { /* 非 JSON 时保留通用提示 */ }

                result.Conflict = true;
                result.Message = string.IsNullOrEmpty(detail)
                    ? "上传与服务器版本不一致，已进入待审队列"
                    : detail;
                _state.SaveConflict(result.Message, result.Head, hashes);
                _audit.Log("upload-conflict", $"{message} -> {result.Message}", ok: false);
                return result;
            }

            if (!resp.IsSuccessStatusCode)
            {
                result.Message = $"上传失败：HTTP {(int)resp.StatusCode}（{Truncate(raw, 200)}）";
                _audit.Log("upload-fail", $"{url} -> {(int)resp.StatusCode}", ok: false);
                return result;
            }

            using var okDoc = JsonDocument.Parse(raw);
            var root = okDoc.RootElement;
            result.Head = root.TryGetProperty("head", out var head) ? head.GetString() ?? "" : "";
            result.Files = root.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
                : Array.Empty<string>();
            result.Ok = true;
            result.Version = root.TryGetProperty("version", out var version) ? version.GetString() ?? "" : "";
            result.UploadedAt = DateTimeOffset.Now;
            var unchanged = root.TryGetProperty("unchanged", out var chg) && chg.ValueKind == JsonValueKind.True;
            var serverDetail = root.TryGetProperty("message", out var msg) ? msg.GetString() ?? "" : "";
            result.Message = unchanged
                ? (string.IsNullOrEmpty(serverDetail) ? "内容与云端一致，无需上传" : serverDetail)
                : $"已上传 {result.Files.Count} 个配置（{message}）";
            _state.SaveUploaded(result.Head, result.Version, hashes, contentHash);
            _audit.Log(unchanged ? "upload-noop" : "upload",
                unchanged
                    ? $"{message} head={result.Head[..Math.Min(12, result.Head.Length)]}"
                    : $"{message} files={result.Files.Count} head={result.Head[..Math.Min(12, result.Head.Length)]}",
                ok: true);
            if (!unchanged)
                _notifications.NotifySyncCompleted("upload-ok", result.Version, null, contentHash);
            return result;
        }
        catch (Exception ex)
        {
            result.Message = $"上传异常：{ex.GetType().Name}: {ex.Message}";
            _audit.Log("upload-exception", result.Message, ok: false);
            return result;
        }
    }

    /// <summary>
    /// 指令的独立短周期轮询。即使配置文件一个字没变，管理员在服务器上点的命令也能很快落地。
    /// 端点只回队列，不回快照；按 id 去重，所以轮询本身是只读的、可重复调用。
    /// </summary>
    private async Task RunCommandLoopAsync(CancellationToken ct)
    {
        // 指令每 10 秒轮询一次，旧实现每次 new 一个 HttpClient → 每次都重新 DNS+TCP+TLS 握手。
        // 教室机经 CDN 时单次握手就可能超过 1 秒，轮询越密越容易撞上 15 秒超时；这里复用同一客户端
        // 走 keep-alive，仅在服务器地址/代理/超时配置变化时重建。退出时释放。
        RemoteHttpClient? sharedHttp = null;
        var sharedKey = "";
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var cfg = _configStore.Load();
                var seconds = cfg.CommandPollSeconds is < 5 or > 3600 ? 10 : cfg.CommandPollSeconds;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (!IsOperational(cfg) || !cfg.EnableCommandQueue) continue;

                var key = RemoteEndpoints.ConnectionKey(cfg);
                if (sharedHttp is null || !string.Equals(sharedKey, key, StringComparison.Ordinal))
                {
                    sharedHttp?.Dispose();
                    sharedHttp = new RemoteHttpClient(cfg);
                    sharedKey = key;
                }

                try
                {
                    await PollCommandsOnceAsync(cfg, ct, sharedHttp).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _audit.Log("command-poll-exception", $"{ex.GetType().Name}: {ex.Message}", ok: false);
                }
            }
        }
        finally
        {
            sharedHttp?.Dispose();
        }
    }

    private async Task PollCommandsOnceAsync(RemoteConfig cfg, CancellationToken ct, RemoteHttpClient? sharedHttp = null)
    {
        if (!IsOperational(cfg) || !cfg.EnableCommandQueue) return;
        string raw;
        string? headerSignature = null;
        var ownedHttp = sharedHttp is null ? new RemoteHttpClient(cfg) : null;
        var http = sharedHttp ?? ownedHttp!;
        try
        {
            using var resp = await http.SendAsync(
                serverUrl => BuildRequest(cfg, RemoteEndpoints.BuildCommandUrl(cfg, serverUrl)),
                ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                // 多设备没填名字、令牌过期等只记日志，别把配置同步的状态污染成失败。
                _audit.Log("command-poll-fail", $"HTTP {(int)resp.StatusCode}", ok: false);
                return;
            }
            if (resp.Headers.TryGetValues("X-ClassExland-Signature", out var values))
                headerSignature = values.FirstOrDefault();
            raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            ownedHttp?.Dispose();
        }

        if (!SafeConfigWriter.IsValidJson(raw)) return;
        if (!string.IsNullOrEmpty(cfg.HmacSecret) && !VerifySignature(raw, headerSignature, "", cfg.HmacSecret))
        {
            _audit.Log("command-poll-hmac", "签名不匹配，忽略本批指令", ok: false);
            return;
        }

        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("commands", out var arr) || arr.ValueKind != JsonValueKind.Array) return;

        var done = new HashSet<string>(_state.LoadAppliedCommandIds(), StringComparer.Ordinal);
        var fresh = new List<RemoteCommand>();
        foreach (var el in arr.EnumerateArray())
        {
            var cmd = el.Deserialize<RemoteCommand>();
            if (cmd is null || string.IsNullOrWhiteSpace(cmd.Command)) continue;
            var id = string.IsNullOrWhiteSpace(cmd.Id)
                ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cmd.Command)))
                : cmd.Id;
            cmd.Id = id;
            if (done.Contains(id)) continue;
            fresh.Add(cmd);
        }
        if (fresh.Count == 0) return;

        // 指令会改配置文件，必须与同步/上传互斥；抢不到就留到下一轮（服务端队列不删）。
        if (!await _syncGate.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false))
        {
            _audit.Log("command-defer", "同步进行中，本批指令留到下轮", ok: true);
            return;
        }
        try
        {
            _stage = "执行远程指令";
            var report = new SyncReport();
            // 执行成功的 id 由 ExecuteCommandsAsync 记录；失败的留在服务端队列里，下轮再试。
            await ExecuteCommandsAsync(fresh, cfg, report, ct).ConfigureAwait(false);
        }
        finally
        {
            _stage = "空闲";
            _syncGate.Release();
        }
    }

    /// <summary>清单里的指令与 command.php 拉到的指令共用同一执行/去重路径。</summary>
    private async Task ExecuteCommandsAsync(
        IEnumerable<RemoteCommand> commands, RemoteConfig cfg, SyncReport report, CancellationToken ct)
    {
        if (_dispatcher is null)
        {
            report.Add("命令层（AddCommandBridge）未注册，跳过指令队列");
            _audit.Log("command-skip", "ICommandDispatcher 未注册", ok: false);
            return;
        }

        var done = new HashSet<string>(_state.LoadAppliedCommandIds(), StringComparer.Ordinal);
        var succeeded = new List<string>();
        var outcomes = new List<RemoteCommandOutcome>();
        foreach (var command in commands)
        {
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(command.Id) && !done.Add(command.Id)) continue;
            if (string.IsNullOrWhiteSpace(command.Id))
            {
                command.Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(command.Command)));
                if (!done.Add(command.Id)) continue;
            }

            try
            {
                if (!IsOperational(cfg)) throw new OperationCanceledException("远程同步已停用");
                var request = new CommandRequest(
                    command.Command, command.Args, "remote", command.Apply, command.DryRun);
                var result = await _dispatcher.ExecuteAsync(request, ct).ConfigureAwait(false);
                report.Add($"指令 {command.Command}: {(result.Ok ? "ok" : result.Message)}");
                _audit.Log("command", $"{command.Command}: {result.Message}", ok: result.Ok);
                outcomes.Add(NewOutcome(command, result.Ok, result.Message, SanitizeCommandData(result.Data, cfg)));
                // 只有 dispatcher 明确成功才确认。失败/异常保留在服务端队列，下轮重试。
                if (result.Ok)
                {
                    if (!_state.MarkCommandApplied(command.Id)) report.FailedCommandCount++;
                    else succeeded.Add(command.Id);
                }
                else
                {
                    report.FailedCommandCount++;
                }
            }
            catch (Exception ex)
            {
                report.FailedCommandCount++;
                report.Add($"指令 {command.Command} 异常：{ex.Message}");
                _audit.Log("command-exception", $"{command.Command}: {ex.Message}", ok: false);
                outcomes.Add(NewOutcome(command, false, $"异常：{ex.GetType().Name}: {ex.Message}", null));
            }
        }

        // 执行成功必须回报服务端，否则指令会一直挂在队列里（管理页永远显示待执行）。
        // 失败结果也一起回传：服务端会记 attempts 和 last_result，但不会把指令从队列删掉。
        if (succeeded.Count > 0 || outcomes.Count > 0)
            await AckCommandsAsync(cfg, succeeded, outcomes, ct).ConfigureAwait(false);
    }

    private static RemoteCommandOutcome NewOutcome(
        RemoteCommand command, bool ok, string message, JsonElement? data)
        => new()
        {
            Id = command.Id,
            Command = command.Command,
            Ok = ok,
            Message = Truncate(message, 500),
            Data = data,
            At = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };

    /// <summary>命令数据可能包含 token/路径/IP；结果回传前统一脱敏，并限制在 16 KB 内。</summary>
    private static JsonElement? SanitizeCommandData(object? data, RemoteConfig cfg)
    {
        if (data is null) return null;
        try
        {
            var sanitized = BridgeRedaction.Sanitize(data, cfg.BearerToken, cfg.HmacSecret);
            var json = sanitized.GetRawText();
            if (json.Length <= 16384) return sanitized;
            return JsonSerializer.SerializeToElement(new
            {
                truncated = true,
                originalBytes = json.Length,
                preview = Truncate(json, 8000)
            });
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把执行成功的指令 id 与每次执行结果回报给 command.php。</summary>
    private async Task AckCommandsAsync(
        RemoteConfig cfg, IReadOnlyList<string> ids, IReadOnlyList<RemoteCommandOutcome> outcomes, CancellationToken ct)
    {
        try
        {
            using var http = new RemoteHttpClient(cfg);
            var payload = System.Text.Json.JsonSerializer.Serialize(
                new { ack = ids, results = outcomes, device = cfg.DeviceName },
                RemoteJson.Options);
            using var resp = await http.SendAsync(serverUrl =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post,
                    RemoteEndpoints.BuildCommandUrl(cfg, serverUrl))
                {
                    Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
                };
                // command.php 与 manifest/command 拉取一样要求 Bearer；漏掉会 401，
                // 指令永远无法从服务端队列移除，只能靠本地 id 去重掩盖。
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.BearerToken);
                var version = typeof(RemoteSyncModule).Assembly.GetName().Version?.ToString();
                if (!string.IsNullOrEmpty(version))
                    request.Headers.TryAddWithoutValidation("X-ClassExland-Version", version);
                return request;
            // 高危命令（plugin.update / host.restart）执行成功后宿主会立刻退出，
            // 传入的 ct 会被关闭流程取消，ACK 来不及发出，指令永远留在服务端队列。
            // 这里用独立 token 保证 ACK 在退出前完成。
            }, CancellationToken.None).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                _audit.Log("command-ack-fail", $"HTTP {(int)resp.StatusCode}", ok: false);
        }
        catch (Exception ex)
        {
            // 回报失败不影响本地去重状态，下轮会再拉一次同样的指令并被本地过滤掉。
            _audit.Log("command-ack-exception", $"{ex.GetType().Name}: {ex.Message}", ok: false);
        }
    }

    private static string Truncate(string text, int max)
        => string.IsNullOrEmpty(text) ? "" : (text.Length > max ? text[..max] : text);
}
