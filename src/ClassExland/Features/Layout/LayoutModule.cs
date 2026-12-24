using System.Reflection;
using ClassExland.Contracts;
using ClassIsland.Shared;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Layout;

/// <summary>
/// 界面切换编排，同时实现 ILayoutService 供 Bridge 的 layout.switch/current 命令复用。
/// 时间源来自 IBellTimeline 与宿主每秒 tick；ClassEnd 到达时立即应用下课布局。
///
/// 优先级：手动 class/break &gt; 指定星期时间规则 &gt; 当前稳定锚点 &gt; class/break 兜底。
/// 每次选择递增 version，应用串行化；旧应用任务即使恰好完成，也不能覆盖新选择。
/// </summary>
public sealed class LayoutModule : IHostedService, ILayoutService, ILayoutReloadService
{
    private readonly IBellTimeline _timeline;
    private readonly ILayoutApplier _applier;
    private readonly LayoutConfigStore _store;
    private readonly LayoutLog _log;
    private object? _hostLessonsService;
    private object? _exactTimeService;
    private EventInfo? _mainTimerEvent;
    private Delegate? _mainTimerDelegate;

    /// <summary>
    /// 宿主主计时器是否<b>真正挂上</b>。不能用 <c>_mainTimerEvent is not null</c> 代替：
    /// 事件对象拿到后 AddEventHandler 仍可能抛异常（审查 P2-1），那时既没有 tick 也没有兜底循环。
    /// </summary>
    private bool _tickAttached;
    private MethodInfo? _exactTimeMethod;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private static readonly TimeSpan HostVerifyInterval = TimeSpan.FromSeconds(5);
    private string _currentLayout = "";
    private string _currentMode = "normal";
    private int? _dockBeforeDinner;
    private bool _skipDinnerCompactNext;
    private readonly HashSet<string> _dinnerMasksFired = new(StringComparer.Ordinal);
    private long _selectionVersion;
    private bool _manualOverrideActive;
    private DateTimeOffset? _lastHostVerifyAt;
    private BellMoment? _lastLayoutMoment;
    private VirtualTimeState _lastLayoutMomentState;
    private CancellationTokenSource? _stopCts;

    public LayoutModule(IBellTimeline timeline, ILayoutApplier applier, LayoutConfigStore store, LayoutLog log)
    {
        _timeline = timeline;
        _applier = applier;
        _store = store;
        _log = log;
    }

    // ---- ILayoutService（反射契约：只带 target 一个参数）----

    public string CurrentLayout
    {
        get { lock (_gate) return _currentLayout; }
    }

    public async Task<bool> SwitchToAsync(string target)
    {
        try
        {
            var config = _store.Load();
            var resolved = LayoutPolicy.ResolveCommandTarget(target, config);
            if (!resolved.Ok)
            {
                _log.Warn($"忽略未知布局目标：{target}（{resolved.Error}）");
                return false;
            }

            lock (_gate) _manualOverrideActive = true;
            _skipDinnerCompactNext = true;
            try
            {
                return await ApplyResolvedAsync(resolved.Target, config, force: false, ct: default).ConfigureAwait(false);
            }
            finally
            {
                _skipDinnerCompactNext = false;
            }
        }
        catch (Exception ex)
        {
            _log.Error($"SwitchToAsync 异常：{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>配置写入后重载并强制重应用当前目标；目标已删除时重新按锚点/兜底选择。</summary>
    public async Task ReloadAndReapplyAsync(CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var config = _store.Load();
            if (!config.Enabled)
            {
                await _applyGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    lock (_gate) _selectionVersion++;
                }
                finally
                {
                    _applyGate.Release();
                }
                return;
            }
            string target;
            lock (_gate)
            {
                target = _currentLayout;
                if (target.Length == 0 || !LayoutPolicy.ResolveCommandTarget(target, config).Ok)
                    _manualOverrideActive = false;
            }
            if (target.Length == 0 || !LayoutPolicy.ResolveCommandTarget(target, config).Ok)
                target = ResolveAutomatic(config) ?? "";
            if (target.Length == 0) return;

            await ApplyResolvedAsync(target, config, force: true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* 调用方取消 */ }
        catch (Exception ex)
        {
            _log.Error($"ReloadAndReapplyAsync 异常：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task<bool> ApplyResolvedAsync(string target, LayoutConfig config, bool force,
        CancellationToken ct, bool respectManualOverride = false, bool requireEnabled = false)
    {
        var now = GetNow();
        var allowDinnerCompact = !_skipDinnerCompactNext;
        var dinnerCompact = allowDinnerCompact && IsDinnerCompactActive(config, now, out _);
        var mode = dinnerCompact ? "dinner-compact" : "normal";
        long version;
        lock (_gate)
        {
            if (requireEnabled && !_store.Load().Enabled) return false;
            if (respectManualOverride && _manualOverrideActive) return false;
            if (!force && _currentLayout == target && _currentMode == mode)
            {
                _selectionVersion++;
                return true;
            }
            version = ++_selectionVersion;
        }
        LayoutApplyRequest request;
        int? restoreDock = null;
        if (dinnerCompact)
        {
            if (_currentMode != "dinner-compact" && _dockBeforeDinner is null)
                _dockBeforeDinner = _applier.ReadWindowDockingLocation() ?? 1;
            request = new LayoutApplyRequest("dinner-compact", config.DinnerCompactComponentConfig,
                config.DinnerCompactScale, config.DinnerCompactOpacity, config.DinnerCompactDockLocation);
        }
        else
        {
            request = CreateRequest(target, config);
            if (_dockBeforeDinner.HasValue)
            {
                restoreDock = _dockBeforeDinner;
                request = request with { WindowDockingLocation = restoreDock };
            }
        }
        try
        {
            await _applyGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (_gate)
                {
                    if (version != _selectionVersion) return false; // 已被更新选择取代
                    if (requireEnabled && !_store.Load().Enabled) return false;
                }
                var result = await _applier.ApplyAsync(request, ct).ConfigureAwait(false);
                lock (_gate)
                {
                    if (version != _selectionVersion) return false;
                    if (requireEnabled && !_store.Load().Enabled) return false;
                    if (result.Ok)
                    {
                        _currentLayout = target;
                        _currentMode = mode;
                        if (!dinnerCompact) _dockBeforeDinner = null;
                    }
                }
                if (result.Ok)
                    _log.Info(dinnerCompact ? $"布局已切换为 {target}（晚间食紧凑倒计时）" : $"布局已切换为 {target}");
                else
                    _log.Warn($"布局切换失败（{target}）：{result.Message}");
                return result.Ok;
            }
            finally
            {
                _applyGate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            _log.Error($"布局应用异常（{target}）：{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private static LayoutApplyRequest CreateRequest(string target, LayoutConfig config)
    {
        if (target.Equals("class", StringComparison.OrdinalIgnoreCase))
            return new(target, config.ClassComponentConfig, config.ClassScale, config.ClassOpacity);
        if (target.Equals("break", StringComparison.OrdinalIgnoreCase))
            return new(target, config.BreakComponentConfig, config.BreakScale, config.BreakOpacity);
        var named = config.Targets[target];
        return new(target, named.ComponentConfig, named.Scale, named.Opacity);
    }

    private static bool TryGetDinnerRule(LayoutConfig config, DateTimeOffset now, out DateTimeOffset endAt)
    {
        endAt = default;
        if (!config.DinnerCompactEnabled) return false;
        foreach (var rule in (config.TimeRules ?? new List<LayoutTimeRule>()).Where(r => r is { Enabled: true }))
        {
            if (string.IsNullOrEmpty(rule.Name) || rule.Name.IndexOf("晚间食", StringComparison.Ordinal) < 0) continue;
            if (rule.DaysOfWeek.Count > 0 && !rule.DaysOfWeek.Contains(now.DayOfWeek)) continue;
            if (rule.EndTime <= rule.StartTime) continue;
            var dayStart = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
            var start = dayStart + rule.StartTime.ToTimeSpan();
            var end = dayStart + rule.EndTime.ToTimeSpan();
            if (now < start || now >= end) continue;
            endAt = end;
            return true;
        }
        return false;
    }

    private static bool IsDinnerCompactActive(LayoutConfig config, DateTimeOffset now, out TimeSpan remaining)
    {
        remaining = TimeSpan.Zero;
        if (!TryGetDinnerRule(config, now, out var endAt)) return false;
        remaining = endAt - now;
        var lead = TimeSpan.FromSeconds(Math.Clamp(config.DinnerCompactLeadSeconds, 30, 1800));
        return remaining > TimeSpan.Zero && remaining <= lead;
    }

    /// <summary>晚间食最后 5 分钟的 3 分钟 / 1 分钟 / 30 秒蓝色横幅（无音效、无强调特效）。</summary>
    private void CheckDinnerMasks(LayoutConfig config, DateTimeOffset now)
    {
        try
        {
            if (!TryGetDinnerRule(config, now, out var endAt)) return;
            var remaining = endAt - now;
            if (remaining <= TimeSpan.Zero) return;
            var day = now.ToString("yyyyMMdd");
            if (_dinnerMasksFired.Count > 0 && !_dinnerMasksFired.Any(k => k.StartsWith(day, StringComparison.Ordinal)))
                _dinnerMasksFired.Clear();
            foreach (var (seconds, text) in new[] { (180, "还剩 3 分钟"), (60, "还剩 1 分钟"), (30, "还剩 30 秒") })
            {
                if (remaining > TimeSpan.FromSeconds(seconds) || remaining <= TimeSpan.FromSeconds(seconds - 2)) continue;
                var key = day + "|" + seconds;
                if (!_dinnerMasksFired.Add(key)) continue;
                var notifier = ResolveDinnerNotifier();
                if (notifier is null) continue;
                notifier.ShowMask(text);
                _log.Info($"晚间食倒计时提示：{text}");
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"晚间食倒计时提示异常：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static DinnerCountdownNotifier? ResolveDinnerNotifier()
    {
        try
        {
            return IAppHost.TryGetService<IEnumerable<IHostedService>>()
                ?.OfType<DinnerCountdownNotifier>()
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private string? ResolveAutomatic(LayoutConfig? config = null, DateTimeOffset? now = null)
        => LayoutPolicy.ResolveAutomaticTarget(config ?? _store.Load(), _timeline.VirtualState,
            ResolveStableId(_timeline.VirtualState), now ?? GetNow(), _timeline.NextPrepareBell);

    private async Task ApplyAutomaticAsync(VirtualTimeState state, string? stableId, DateTimeOffset now, bool force = false)
    {
        var config = _store.Load();
        if (!config.Enabled) return;
        var target = LayoutPolicy.ResolveAutomaticTarget(config, state,
            ResolveStableId(state) ?? stableId, now, _timeline.NextPrepareBell);
        if (target is null) return;

        await ApplyResolvedAsync(target, config, force, default,
            respectManualOverride: true, requireEnabled: true).ConfigureAwait(false);
    }

    private string? ResolveStableId(VirtualTimeState state)
    {
        if (state is VirtualTimeState.PrepareOnClass or VirtualTimeState.OnClass)
        {
            if (_lastLayoutMoment?.StableId is { } eventStableId) return eventStableId;
            if (_timeline.Current is { Kind: BellMomentKind.PrepareBell or BellMomentKind.ClassOnNotice } current &&
                current.StableId is { } currentStableId)
                return currentStableId;
        }
        return _timeline.CurrentSegment?.StableId;
    }

    // ---- IHostedService ----

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var config = _store.Load();
            if (!config.Enabled) _log.Info("LayoutModule 已启动（Enabled=false，仅响应手动切换）");
            _timeline.MomentReached += OnMomentReached;
            _timeline.VirtualStateChanged += OnVirtualStateChanged;
            SubscribeHostTimer();
            _log.Info($"LayoutModule 已订阅 IBellTimeline，Enabled={config.Enabled}，主计时器已挂接={_tickAttached}");

            _stopCts?.Cancel();
            _stopCts?.Dispose();
            _stopCts = new CancellationTokenSource();
            if (!cancellationToken.IsCancellationRequested)
            {
                // 宿主主计时器确实挂上时，tick 已经每秒驱动一次对账；再开一条 1 秒循环等于
                // 同一件事每秒做两遍（读配置 + 回读宿主状态），现场表现为周期性卡顿。
                // 只有「没挂上」（宿主版本变化、事件不可用、挂接抛异常）才用循环兜底，
                // 正常路径只做一次启动即对账。判据必须是 _tickAttached 而不是事件对象存在。
                if (!_tickAttached)
                {
                    _log.Info("布局对账使用 1 秒兜底循环（宿主主计时器不可用）");
                    _ = ReconcileUntilStoppedAsync(_stopCts.Token);
                }
                else
                {
                    _ = ReconcileOnceAsync(_stopCts.Token);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"LayoutModule.StartAsync 异常：{ex.GetType().Name}: {ex.Message}");
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            _timeline.MomentReached -= OnMomentReached;
            _timeline.VirtualStateChanged -= OnVirtualStateChanged;
            if (_tickAttached && _hostLessonsService is not null && _mainTimerEvent is not null && _mainTimerDelegate is not null)
                _mainTimerEvent.RemoveEventHandler(_hostLessonsService, _mainTimerDelegate);
            _hostLessonsService = null;
            _exactTimeService = null;
            _mainTimerEvent = null;
            _mainTimerDelegate = null;
            _tickAttached = false;
            _exactTimeMethod = null;
            _stopCts?.Cancel();
            _stopCts?.Dispose();
            _stopCts = null;
            lock (_gate)
            {
                _selectionVersion++;
            }
            _log.Info("LayoutModule 已停止");
        }
        catch (Exception ex)
        {
            _log.Error($"LayoutModule.StopAsync 异常：{ex.GetType().Name}: {ex.Message}");
        }
        return Task.CompletedTask;
    }

    private void SubscribeHostTimer()
    {
        var lessonsType = Type.GetType("ClassIsland.Core.Abstractions.Services.ILessonsService, ClassIsland.Core");
        if (lessonsType is null) return;
        var lessons = HostServiceResolver.TryGet(lessonsType);
        if (lessons is null) return;
        _hostLessonsService = lessons;
        var mainTimerEvent = lessonsType.GetEvent("PostMainTimerTicked");
        if (mainTimerEvent?.EventHandlerType is not { } handlerType)
        {
            _mainTimerEvent = null;
            _mainTimerDelegate = null;
            _tickAttached = false;
            return;
        }
        if (!TryAttachMainTimer(lessons, mainTimerEvent, handlerType)) return;

        var exactType = Type.GetType("ClassIsland.Core.Abstractions.Services.IExactTimeService, ClassIsland.Core");
        if (exactType is null) return;
        _exactTimeService = HostServiceResolver.TryGet(exactType);
        _exactTimeMethod = exactType.GetMethod("GetCurrentLocalDateTime");
    }

    /// <summary>
    /// 创建处理器并真正挂到宿主主计时器事件上。原实现在这里让异常冒泡到 StartAsync 的 catch，
    /// 而兜底分支只看事件对象是否为 null —— 事件对象已赋值，于是既没有 1 秒循环、也没有启动对账，
    /// 布局只在铃声/虚拟状态变化时切换，失去每秒纠偏（审查 P2-1）。
    /// 现在挂接失败在本方法内吞掉并把状态清干净，StartAsync 据 <see cref="_tickAttached"/> 走兜底循环。
    /// </summary>
    private bool TryAttachMainTimer(object service, EventInfo mainTimerEvent, Type handlerType)
    {
        try
        {
            var handler = Delegate.CreateDelegate(handlerType, this, nameof(OnMainTimerTicked));
            mainTimerEvent.AddEventHandler(service, handler);
            _mainTimerEvent = mainTimerEvent;
            _mainTimerDelegate = handler;
            _tickAttached = true;
            return true;
        }
        catch (Exception ex)
        {
            _mainTimerEvent = null;
            _mainTimerDelegate = null;
            _tickAttached = false;
            _log.Warn($"宿主主计时器挂接失败，布局对账改用 1 秒兜底循环：" +
                      $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private void OnMainTimerTicked(object? sender, EventArgs e)
    {
        try
        {
            _ = ReconcileAsync(GetNow());
        }
        catch (Exception ex)
        {
            _log.Warn($"布局对账 tick 异常：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task ReconcileAsync(DateTimeOffset now)
    {
        var config = _store.Load();
        if (!config.Enabled) return;
        CheckDinnerMasks(config, now);
        var state = _timeline.VirtualState;
        var target = LayoutPolicy.ResolveAutomaticTarget(config, state,
            ResolveStableId(state), now, _timeline.NextPrepareBell);
        if (target is null) return;
        var mode = IsDinnerCompactActive(config, now, out _) ? "dinner-compact" : "normal";
        bool sameAsCurrent;
        lock (_gate) sameAsCurrent = _currentLayout == target && _currentMode == mode;
        if (sameAsCurrent)
        {
            // 目标没变不代表宿主真实布局没变：定期回读并纠正被外部改动的宿主状态。
            await VerifyHostStateAsync(target, config, now).ConfigureAwait(false);
            return;
        }

        await ApplyResolvedAsync(target, config, force: false, default,
            respectManualOverride: true, requireEnabled: true).ConfigureAwait(false);
    }

    /// <summary>
    /// 回读宿主真实布局并与目标比较：每 HostVerifyInterval 最多回读一次，
    /// 不一致时强制重新应用。全程 try/catch，异常不得抛到 tick 外（宿主会禁用抛异常的插件）。
    /// </summary>
    private async Task VerifyHostStateAsync(string target, LayoutConfig config, DateTimeOffset now)
    {
        try
        {
            if (!config.VerifyHostState) return;
            long versionAtRead;
            bool compactMode;
            lock (_gate)
            {
                if (_lastHostVerifyAt is { } last && now - last < HostVerifyInterval) return;
                _lastHostVerifyAt = now;
                versionAtRead = _selectionVersion;
                compactMode = _currentMode == "dinner-compact";
            }

            LayoutSnapshot? actual;
            try
            {
                actual = _applier.ReadCurrent();
            }
            catch (Exception ex)
            {
                _log.Warn($"回读宿主布局失败：{ex.GetType().Name}: {ex.Message}");
                return;
            }
            if (actual is null) return;

            var expected = compactMode
                ? new LayoutApplyRequest("dinner-compact", config.DinnerCompactComponentConfig,
                    config.DinnerCompactScale, config.DinnerCompactOpacity, config.DinnerCompactDockLocation)
                : CreateRequest(target, config);
            if (LayoutStateMatcher.Matches(actual, expected)) return;

            lock (_gate)
            {
                // 回读期间用户可能已手动切换，旧的纠正不再覆盖新选择。
                if (_selectionVersion != versionAtRead || _currentLayout != target || (_currentMode == "dinner-compact") != compactMode) return;
            }

            _log.Warn($"宿主布局被改动，已纠正：期望 {expected.ComponentConfig}/{expected.Scale:0.###}/{expected.Opacity:0.###}，" +
                      $"实际 {actual.ComponentConfig}/{actual.Scale:0.###}/{actual.Opacity:0.###}");
            await ApplyResolvedAsync(target, config, force: true, default,
                respectManualOverride: false, requireEnabled: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"宿主布局对账异常：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private DateTimeOffset GetNow()
    {
        try
        {
            if (_exactTimeService is not null && _exactTimeMethod is not null
                && _exactTimeMethod.Invoke(_exactTimeService, null) is DateTime value)
                return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Local));
        }
        catch
        {
            // 宿主精确时间不可用时退回系统时间。
        }
        return DateTimeOffset.Now;
    }

    /// <summary>启动瞬间对账一次（课表可能已经处于上课中），之后交给宿主 tick。</summary>
    private async Task ReconcileOnceAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        try
        {
            await ReconcileAsync(GetNow()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"启动布局对账失败：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task ReconcileUntilStoppedAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    // 启动立即对账；None（例如课表尚未加载）时每秒低频重试，不依赖一次性延时任务。
                    await ReconcileAsync(GetNow()).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // 单次宿主应用失败不能终止整个重试循环。
                    _log.Warn($"单次布局对账失败：{ex.GetType().Name}: {ex.Message}");
                }
                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* 正常停止 */ }
        catch (Exception ex)
        {
            _log.Error($"布局持续对账异常：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private void OnMomentReached(object? sender, BellMoment moment)
    {
        try
        {
            var config = _store.Load();
            if (!config.Enabled || moment is null) return;
            switch (moment.Kind)
            {
                case BellMomentKind.PrepareBell:
                case BellMomentKind.ClassOnNotice:
                case BellMomentKind.ClassPrepare:
                {
                    lock (_gate)
                    {
                        _manualOverrideActive = false;
                        _lastLayoutMoment = moment;
                        _lastLayoutMomentState = _timeline.VirtualState;
                    }
                    var target = LayoutPolicy.ResolveAutomaticTarget(config, _timeline.VirtualState,
                        ResolveStableId(_timeline.VirtualState), GetNow(), _timeline.NextPrepareBell);
                    if (target is not null)
                        _ = ApplyResolvedAsync(target, config, force: false, default,
                            respectManualOverride: true, requireEnabled: true);
                    break;
                }
                case BellMomentKind.ClassEnd:
                    lock (_gate)
                    {
                        _manualOverrideActive = false;
                        _lastLayoutMoment = moment;
                        _lastLayoutMomentState = _timeline.VirtualState;
                    }
                    ScheduleBreak();
                    break;
                // PreClassNotice / ActivityAdvanceNotice 不改布局。
            }
        }
        catch (Exception ex)
        {
            _log.Error($"OnMomentReached 异常：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private void OnVirtualStateChanged(object? sender, VirtualTimeState state)
    {
        try
        {
            lock (_gate)
            {
                if (ReferenceEquals(_timeline.Current, _lastLayoutMoment)
                    && state == _lastLayoutMomentState)
                {
                    _lastLayoutMoment = null;
                    return;
                }
                _lastLayoutMoment = null;
                _manualOverrideActive = false;
            }
            _ = ApplyAutomaticAsync(state, _timeline.CurrentSegment?.StableId, GetNow());
        }
        catch (Exception ex)
        {
            _log.Error($"OnVirtualStateChanged 异常：{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// ClassEnd 已由 BellTimelineCalculator 延迟到 T_end + D；收到后立即按当前规则、锚点和状态兜底应用。
    /// 这里不再读取宿主 CurrentState，也不额外等待。
    /// </summary>
    private void ScheduleBreak()
    {
        try
        {
            _ = ApplyAutomaticAsync(_timeline.VirtualState, _timeline.CurrentSegment?.StableId, GetNow());
        }
        catch (Exception ex)
        {
            _log.Error($"ScheduleBreak 异常：{ex.GetType().Name}: {ex.Message}");
        }
    }
}
