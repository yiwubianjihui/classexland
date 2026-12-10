using System.Net.Http.Headers;
using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Remote;
using ClassExland.Infra;
using ClassExland.Updater;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Update;

/// <summary>远程签名更新编排：检查、下载、同卷暂存、安全窗口、外部更新器与一次性通知。</summary>
public sealed class PluginUpdateService : IPluginUpdateService, IHostedService, IDisposable
{
    /// <summary>存在该文件时关闭后台自动检查（只保留手动检查/下载）。</summary>
    public const string AutoCheckDisableFile = "plugin-update.disabled";
    /// <summary>后台自动检查间隔；只在检查到新版本时自动下载并暂存，绝不自动应用或重启宿主。</summary>
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);

    private static readonly TimeSpan AutoCheckFirstDelay = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan AutoCheckPoll = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly RemoteConfigStore _configStore;
    private readonly IPluginPaths _paths;
    private readonly IPluginUpdateEnvironment _environment;
    private readonly IPluginUpdateClock _clock;
    private readonly IPluginUpdateTransport _transport;
    private readonly IPluginUpdateProcessLauncher _launcher;
    private readonly IPluginUpdateNotifications? _notifications;
    private readonly UpdateOptionsStore _optionsStore;
    private UpdateOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusGate = new();
    private CancellationTokenSource? _lifetime;
    private Task? _timerTask;
    private PluginUpdateState _state = new();

    public PluginUpdateService(RemoteConfigStore configStore, IPluginPaths paths, IPluginUpdateEnvironment environment,
        IPluginUpdateClock clock, IPluginUpdateTransport? transport = null, IPluginUpdateProcessLauncher? launcher = null,
        IPluginUpdateNotifications? notifications = null, UpdateOptionsStore? optionsStore = null)
    {
        _configStore = configStore;
        _paths = paths;
        _environment = environment;
        _clock = clock;
        _transport = transport ?? new RemoteUpdateHttpAdapter(() => configStore.Load());
        _launcher = launcher ?? new PluginUpdateProcessLauncher();
        _notifications = notifications;
        _optionsStore = optionsStore ?? new UpdateOptionsStore(paths.Get(UpdateOptionsStore.FileName));
        _options = _optionsStore.Load();
    }

    /// <summary>当前生效的自动更新开关（每次读取都回源文件，设置页改完即时生效）。</summary>
    public UpdateOptions Options => _optionsStore.Load();

    public PluginUpdateStatus Status
    {
        get
        {
            lock (_statusGate) return ToStatus(_state);
        }
    }

    private PluginUpdateStatus ToStatus(PluginUpdateState state)
    {
        string current;
        try { current = string.IsNullOrWhiteSpace(state.CurrentVersion) ? _environment.GetInstallation().CurrentVersion : state.CurrentVersion; }
        catch { current = state.CurrentVersion; }
        var options = _optionsStore.Load();
        return new PluginUpdateStatus
        {
            Stage = state.Stage,
            CurrentVersion = current,
            LatestVersion = state.LatestVersion,
            Sha256 = state.Sha256,
            LastError = state.LastError,
            UpdatedAt = state.UpdatedAt,
            InstalledPathDigest = state.InstalledPathDigest,
            StagedPathDigest = state.StagedPathDigest,
            BackupPathDigest = state.BackupPathDigest,
            NotificationPending = state.NotificationPending,
            LastCheckedAt = state.LastCheckedAt,
            AutoApply = options.AutoApply,
            AutoCheck = options.AutoCheck
        };
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // 启动失败绝不能拖垮插件加载：解析不到安装目录时退化为「已停用」，等人工排查。
        try
        {
            var installation = _environment.GetInstallation();
            _state = new PluginUpdateStateStore(_environment.GetStatePath()).Load();
            _state.CurrentVersion = installation.CurrentVersion;
            RecoverInterruptedApply();
            _state.InstalledPathDigest = UpdateProtocol.HashPath(installation.PluginDirectory);
            _state.StagedPathDigest = UpdateProtocol.HashPath(ResolveStagingDirectory());
            Persist(_state);
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (_state.NotificationPending)
                _ = NotifyOnceAsync(_state.LatestVersion ?? installation.CurrentVersion, _lifetime.Token);
            _timerTask = RunAutoCheckLoopAsync(_lifetime.Token);
        }
        catch (Exception ex)
        {
            lock (_statusGate)
            {
                _state.Stage = PluginUpdateStage.Disabled;
                _state.LastError = "插件更新服务启动失败：" + ex.Message;
            }
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var lifetime = _lifetime;
        _lifetime = null;
        lifetime?.Cancel();
        if (_timerTask is not null)
        {
            try { await _timerTask.WaitAsync(cancellationToken); } catch (OperationCanceledException) { }
        }
        lifetime?.Dispose();
    }

    private async Task RunAutoCheckLoopAsync(CancellationToken ct)
    {
        try { await Task.Delay(AutoCheckFirstDelay, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await AutoCheckOnceAsync(ct);
                await TryAutoApplyAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Fail(ex); }
            try { await Task.Delay(AutoCheckPoll, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    /// <summary>
    /// 开关打开时，把已暂存的更新推到安全窗口应用：只在课间/放学且距预备铃超过 60 秒时动手，
    /// 课中与临近预备铃一律等待下一轮。开关关闭时什么都不做。
    /// </summary>
    public async Task TryAutoApplyAsync(CancellationToken ct = default)
    {
        var options = _optionsStore.Load();
        _options = options;
        if (!options.AutoApply) return;
        var snapshot = Status;
        if (!snapshot.Staged || snapshot.Stage == PluginUpdateStage.Applying) return;
        if (!UpdateWindowPolicy.CanApply(_environment.Snapshot(), false)) return;
        var result = await ApplyStagedAsync(false, ct);
        _ = result;
    }

    /// <summary>
    /// 上次停在 Applying 说明宿主已退出、外部更新器可能没来得及收尾。
    /// 已加载的版本等于目标版本即视为成功（补发一次性通知），否则标记失败等待人工处理。
    /// </summary>
    private void RecoverInterruptedApply()
    {
        if (_state.Stage != PluginUpdateStage.Applying) return;
        if (_state.LatestVersion is { } target
            && UpdateProtocol.CompareVersions(_state.CurrentVersion, target) == 0)
        {
            _state.Stage = PluginUpdateStage.Succeeded;
            _state.LastError = null;
            _state.NotificationPending = true;
        }
        else
        {
            _state.Stage = PluginUpdateStage.Failed;
            _state.LastError = "上次更新在切换目录时中断，请检查插件目录与 Backups 备份。";
        }
    }

    /// <summary>
    /// 后台自动检查：节流到 6 小时一次，发现新版本只下载校验并暂存，
    /// 绝不调用 <see cref="ApplyStagedCore"/>，因此永远不会自动重启宿主。
    /// </summary>
    public async Task<PluginUpdateResult> AutoCheckOnceAsync(CancellationToken ct = default)
    {
        var snapshot = Status;
        if (File.Exists(_paths.Get(AutoCheckDisableFile)))
            return new PluginUpdateResult { Ok = true, Stage = snapshot.Stage, Message = "自动检查已由标记文件关闭。" };
        var options = _optionsStore.Load();
        _options = options;
        if (!options.AutoCheck)
            return new PluginUpdateResult { Ok = true, Stage = snapshot.Stage, Message = "自动检查已在设置中关闭。" };
        if (snapshot.Staged || snapshot.Stage == PluginUpdateStage.Applying)
            return new PluginUpdateResult { Ok = true, Stage = snapshot.Stage, Message = "已有待应用的更新，跳过自动检查。" };
        var now = _clock.UtcNow;
        if (snapshot.LastCheckedAt is { } last && now - last < AutoCheckInterval)
            return new PluginUpdateResult { Ok = true, Stage = snapshot.Stage, Message = "未到自动检查间隔。" };
        var config = _configStore.Load();
        if (!config.CanSync() || string.IsNullOrWhiteSpace(config.HmacSecret) || File.Exists(_paths.Get("remote.disabled")))
            return new PluginUpdateResult { Ok = true, Stage = snapshot.Stage, Message = "远程同步未启用或缺少 HMAC，跳过自动检查。" };
        MarkChecked(now);
        // UpdateAsync 内部已捕获异常并把错误写进状态；这里只触发一次「检查 + 按需暂存」。
        return await UpdateAsync(true, false, ct);
    }

    private void MarkChecked(DateTimeOffset at)
    {
        lock (_statusGate)
        {
            _state.LastCheckedAt = at;
            PersistLocked();
        }
    }

    public async Task<PluginUpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            SetStage(PluginUpdateStage.Checking, null);
            var installation = _environment.GetInstallation();
            var config = GetOperationalConfig();
            var check = await CheckCoreAsync(config, installation, ct);
            if (check.Ok)
            {
                if (_state.Stage is PluginUpdateStage.Staged or PluginUpdateStage.RestartPending or PluginUpdateStage.Applying) return check;
                SetStage(check.UpdateAvailable ? PluginUpdateStage.Available : PluginUpdateStage.Idle, null, check.LatestVersion, check.Manifest?.Sha256);
            }
            else SetStage(PluginUpdateStage.Failed, check.Message, check.LatestVersion, check.Manifest?.Sha256);
            return check;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(ex);
            return new PluginUpdateCheckResult { CurrentVersion = _state.CurrentVersion, Message = ex.Message };
        }
        finally { _gate.Release(); }
    }

    public async Task<PluginUpdateResult> UpdateAsync(bool apply, bool restartNow, CancellationToken ct = default)
    {
        if (!apply) return MapCheck(await CheckAsync(ct));
        await _gate.WaitAsync(ct);
        try
        {
            SetStage(PluginUpdateStage.Checking, null);
            var config = GetOperationalConfig();
            var installation = _environment.GetInstallation();
            var check = await CheckCoreAsync(config, installation, ct);
            if (!check.Ok) { SetStage(PluginUpdateStage.Failed, check.Message); return PluginUpdateResult.Fail(_state.Stage, check.Message); }
            if (!check.UpdateAvailable) { SetStage(PluginUpdateStage.Idle, null, check.LatestVersion); return new PluginUpdateResult { Ok = true, Stage = _state.Stage, Message = "当前已是最新版本。", Version = check.LatestVersion }; }
            var manifest = check.Manifest!;
            SetStage(PluginUpdateStage.Downloading, null, manifest.LatestVersion, manifest.Sha256);
            var packagePath = await DownloadAsync(config, installation, manifest, ct);
            string staging;
            try { staging = StagePackage(packagePath, manifest, installation); }
            finally { if (File.Exists(packagePath)) File.Delete(packagePath); }
            _state.StagedPathDigest = UpdateProtocol.HashPath(staging);
            // 暂存完成：restart=now 立即应用；开关自动应用时交给安全窗口策略（课中/临近预备铃会延后）。
            SetStage(PluginUpdateStage.Staged, null, manifest.LatestVersion, manifest.Sha256);
            Persist(_state);
            ct.ThrowIfCancellationRequested();
            if (restartNow) return ApplyStagedCore(true, ct);
            if (_optionsStore.Load().AutoApply) return ApplyStagedCore(false, ct);
            return new PluginUpdateResult
            {
                Ok = true, Deferred = true, Stage = _state.Stage,
                Message = "更新包已校验并暂存；自动应用已关闭，请在安全时段手动应用。",
                Version = manifest.LatestVersion
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(ex);
            return PluginUpdateResult.Fail(_state.Stage, ex.Message);
        }
        finally { _gate.Release(); }
    }

    public async Task<PluginUpdateResult> ApplyStagedAsync(bool restartNow, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_state.Stage is not (PluginUpdateStage.Staged or PluginUpdateStage.RestartPending))
                return PluginUpdateResult.Fail(_state.Stage, "没有可应用的暂存更新。");
            return ApplyStagedCore(restartNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(ex);
            return PluginUpdateResult.Fail(_state.Stage, ex.Message);
        }
        finally { _gate.Release(); }
    }

    private PluginUpdateResult ApplyStagedCore(bool restartNow, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var installation = _environment.GetInstallation();
        var staging = ResolveStagingDirectory();
        var staged = StagedUpdate.Load(staging);
        if (staged.Version != _state.LatestVersion || !staged.Sha256.Equals(_state.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("暂存更新与持久化状态不一致。");
        staged.Verify(staging);
        var snapshot = _environment.Snapshot();
        if (!UpdateWindowPolicy.CanApply(snapshot, restartNow))
        {
            SetStage(PluginUpdateStage.RestartPending, null, staged.Version, staged.Sha256);
            return new PluginUpdateResult { Ok = true, Deferred = true, Stage = _state.Stage, Message = "当前处于上课或预备铃保护窗口，更新已延迟。", Version = staged.Version };
        }
        // 复制运行文件、复核安全窗口之后再写 Applying 并停止宿主；Updater 切换前还会检查截止时间。
        var runtime = _environment.GetUpdaterRuntimeDirectory();
        CopyUpdaterRuntime(runtime);
        snapshot = _environment.Snapshot();
        if (!UpdateWindowPolicy.CanApply(snapshot, restartNow))
            return new PluginUpdateResult { Ok = true, Deferred = true, Stage = _state.Stage, Message = "重启前安全窗口已关闭，更新已取消。", Version = staged.Version };
        var request = new UpdaterRequest
        {
            PluginDirectory = installation.PluginDirectory,
            StagingDirectory = staging,
            BackupDirectory = _environment.GetBackupDirectory(),
            StatePath = _environment.GetStatePath(),
            Version = staged.Version,
            Sha256 = staged.Sha256,
            HostProcessId = _environment.HostProcessId,
            HostExecutable = _environment.GetHostExecutable(),
            HostUsesDotnet = _environment.HostUsesDotnet,
            HostArguments = _environment.GetHostArguments().ToList(),
            HostWorkingDirectory = _environment.GetHostWorkingDirectory(),
            SwitchDeadline = UpdateWindowPolicy.GetSwitchDeadline(snapshot, restartNow)
        };
        UpdateDirectorySwitcher.Validate(request);
        SetStage(PluginUpdateStage.Applying, null, staged.Version, staged.Sha256);
        _launcher.Start(request, runtime);
        try { _environment.StopHost(); }
        catch (Exception ex) { throw new InvalidOperationException("外部更新器已启动，但宿主正常停止失败：" + ex.Message, ex); }
        return new PluginUpdateResult { Ok = true, Stage = PluginUpdateStage.Applying, Message = "已请求宿主正常退出，外部更新器将完成切换与重启。", Version = staged.Version };
    }

    private async Task<PluginUpdateCheckResult> CheckCoreAsync(RemoteConfig config, PluginUpdateInstallation installation, CancellationToken ct)
    {
        byte[] content;
        string? signature;
        var responseServer = RemoteEndpoints.GetServerUrls(config).FirstOrDefault() ?? config.ServerUrl;
        using (var response = await _transport.SendAsync(serverUrl =>
        {
            responseServer = serverUrl;
            var request = new HttpRequestMessage(HttpMethod.Get, PluginUpdateEndpoints.BuildUpdateUrl(config, serverUrl, installation.CurrentVersion));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.BearerToken);
            return request;
        }, ct))
        {
            if (!response.IsSuccessStatusCode) return new PluginUpdateCheckResult { CurrentVersion = installation.CurrentVersion, Message = $"更新检查失败：HTTP {(int)response.StatusCode}。" };
            response.Headers.TryGetValues("X-ClassExland-Signature", out var values);
            signature = values?.FirstOrDefault();
            if (response.Content.Headers.ContentLength > 1024 * 1024) throw new InvalidDataException("更新清单过大。");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > 1024 * 1024) throw new InvalidDataException("更新清单过大。");
                buffer.Write(chunk, 0, read);
            }
            content = buffer.ToArray();
        }
        var manifest = UpdateProtocol.ParseManifest(content, signature, config.HmacSecret, installation.CurrentVersion,
            installation.PluginId, installation.ApiVersion);
        return new PluginUpdateCheckResult
        {
            Ok = true,
            UpdateAvailable = manifest.UpdateAvailable,
            CurrentVersion = installation.CurrentVersion,
            LatestVersion = UpdateProtocol.NormalizeVersion(manifest.LatestVersion),
            Message = manifest.UpdateAvailable ? manifest.Message : "当前已是最新版本。",
            Manifest = manifest
        };
    }

    private async Task<string> DownloadAsync(RemoteConfig config, PluginUpdateInstallation installation, PluginUpdateManifest manifest, CancellationToken ct)
    {
        var directory = _paths.CacheDirectory;
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, $"plugin-update-{Guid.NewGuid():N}.cipx");
        string responseServer = RemoteEndpoints.GetServerUrls(config).FirstOrDefault() ?? config.ServerUrl;
        try
        {
            using var response = await _transport.SendAsync(serverUrl =>
            {
                responseServer = serverUrl;
                var request = new HttpRequestMessage(HttpMethod.Get, PluginUpdateEndpoints.BuildDownloadUrl(config, serverUrl, manifest));
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                return request;
            }, ct);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"更新包下载失败：HTTP {(int)response.StatusCode}。");
            if (response.Content.Headers.ContentLength is > UpdateProtocol.MaxPackageBytes or < 1) throw new InvalidDataException("更新包大小超出安全限制。");
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            await using var destination = File.Create(target);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > UpdateProtocol.MaxPackageBytes) throw new InvalidDataException("更新包超过大小限制。");
                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            destination.Dispose();
            if (total != manifest.Size || new FileInfo(target).Length != manifest.Size) throw new InvalidDataException("更新包大小与清单不一致。");
            if (!UpdateProtocol.Sha256File(target).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新包 SHA256 不匹配。");
            return target;
        }
        catch
        {
            if (File.Exists(target)) File.Delete(target);
            throw;
        }
        finally { _ = responseServer; _ = installation; }
    }

    private string StagePackage(string packagePath, PluginUpdateManifest manifest, PluginUpdateInstallation installation)
    {
        var root = _environment.GetStagingDirectory();
        var staging = Path.Combine(root, UpdateProtocol.NormalizeVersion(manifest.LatestVersion), manifest.Sha256[..16]);
        if (Directory.Exists(staging))
        {
            try { StagedUpdate.Load(staging).Verify(staging); return staging; }
            catch { Directory.Delete(staging, true); }
        }
        Directory.CreateDirectory(root);
        var extracting = staging + ".extract-" + Guid.NewGuid().ToString("N");
        try
        {
            var metadata = UpdateProtocol.ExtractPackage(packagePath, manifest.Sha256, installation.PluginId, installation.ApiVersion, extracting);
            if (metadata.Version != UpdateProtocol.NormalizeVersion(manifest.LatestVersion)) throw new InvalidDataException("包内版本与更新清单不一致。");
            StagedUpdate.Create(packagePath, manifest.Sha256, extracting, metadata).Save(extracting);
            Directory.Move(extracting, staging);
            return staging;
        }
        catch
        {
            if (Directory.Exists(extracting)) Directory.Delete(extracting, true);
            throw;
        }
    }

    private string ResolveStagingDirectory()
    {
        var root = _environment.GetStagingDirectory();
        var hash = _state.Sha256 ?? "";
        return string.IsNullOrWhiteSpace(_state.LatestVersion) || hash.Length != 64
            ? root : Path.Combine(root, UpdateProtocol.NormalizeVersion(_state.LatestVersion), hash[..16]);
    }

    private void CopyUpdaterRuntime(string runtimeDirectory)
    {
        Directory.CreateDirectory(runtimeDirectory);
        var sourceDirectory = Path.GetDirectoryName(typeof(UpdateDirectorySwitcher).Assembly.Location)!;
        foreach (var name in new[] { "ClassExland.Updater.dll", "ClassExland.Updater.deps.json", "ClassExland.Updater.runtimeconfig.json" })
        {
            var source = Path.Combine(sourceDirectory, name);
            if (!File.Exists(source)) throw new InvalidOperationException($"插件包缺少更新器运行文件 {name}。");
            File.Copy(source, Path.Combine(runtimeDirectory, name), true);
        }
    }

    private RemoteConfig GetOperationalConfig()
    {
        var config = _configStore.Load();
        if (!config.CanSync() || File.Exists(_paths.Get("remote.disabled")))
            throw new InvalidOperationException("远程同步已停用或配置不完整。");
        if (string.IsNullOrWhiteSpace(config.HmacSecret)) throw new InvalidOperationException("未配置更新 HMAC 密钥，拒绝自动更新。");
        return config;
    }

    private void SetStage(PluginUpdateStage stage, string? error, string? version = null, string? hash = null)
    {
        lock (_statusGate)
        {
            _state.Stage = stage;
            _state.LastError = error;
            if (version is not null) _state.LatestVersion = version;
            if (hash is not null) _state.Sha256 = hash;
            PersistLocked();
        }
    }

    private void Fail(Exception ex)
    {
        lock (_statusGate)
        {
            _state.Stage = PluginUpdateStage.Failed;
            _state.LastError = ex.Message;
            PersistLocked();
        }
    }

    private void Persist(PluginUpdateState state)
    {
        // 落盘传入的对象。旧实现签名带参数却写死 _state，调用方一旦传快照或换过引用就会存错对象。
        // 锁内只取快照，文件 IO 挪到锁外，避免 UI 线程读状态时被磁盘写入卡住。
        PluginUpdateState snapshot;
        lock (_statusGate) snapshot = state.Clone();
        SaveSnapshot(snapshot);
    }

    private void SaveSnapshot(PluginUpdateState snapshot)
    {
        try
        {
            new PluginUpdateStateStore(_environment.GetStatePath()).Save(snapshot);
        }
        catch (Exception ex)
        {
            lock (_statusGate)
            {
                _state.Stage = PluginUpdateStage.Failed;
                _state.LastError = "更新状态持久化失败：" + ex.Message;
            }
        }
    }

    private void PersistLocked()
    {
        // 调用方已持有 _statusGate；快照后写盘，Monitor 可重入，语义与旧版一致。
        SaveSnapshot(_state.Clone());
    }

    private async Task NotifyOnceAsync(string version, CancellationToken ct)
    {
        lock (_statusGate)
        {
            if (!_state.NotificationPending) return;
            _state.NotificationPending = false;
            PersistLocked();
        }
        try
        {
            if (_notifications is not null) await _notifications.NotifySucceededAsync(version, ct);
        }
        catch { /* 通知失败不得影响更新状态；已消费的一次性通知不重试。 */ }
    }

    private static PluginUpdateResult MapCheck(PluginUpdateCheckResult check) => new()
    {
        Ok = check.Ok,
        Stage = check.Ok ? check.UpdateAvailable ? PluginUpdateStage.Available : PluginUpdateStage.Idle : PluginUpdateStage.Failed,
        Message = check.Message,
        Version = check.LatestVersion
    };

    public void Dispose() => _lifetime?.Cancel();
}
