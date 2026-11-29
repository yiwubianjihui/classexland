using System.Reflection;
using ClassExland.Contracts;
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
    private MethodInfo? _exactTimeMethod;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private string _currentLayout = "";
    private long _selectionVersion;
    private bool _manualOverrideActive;
    private BellMoment? _lastLayoutMoment;
    private VirtualTimeState _lastLayoutMomentState;
    private bool _timeRuleActive;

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

    public async Task SwitchToAsync(string target)
    {
        try
        {
            var config = _store.Load();
            var resolved = LayoutPolicy.ResolveCommandTarget(target, config);
            if (!resolved.Ok)
            {
                _log.Warn($"忽略未知布局目标：{target}（{resolved.Error}）");
                return;
            }

            lock (_gate) _manualOverrideActive = true;
            await ApplyResolvedAsync(resolved.Target, config, force: false, ct: default).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error($"SwitchToAsync 异常：{ex.GetType().Name}: {ex.Message}");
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

    private async Task ApplyResolvedAsync(string target, LayoutConfig config, bool force,
        CancellationToken ct, bool respectManualOverride = false, bool requireEnabled = false)
    {
        long version;
        lock (_gate)
        {
            if (requireEnabled && !_store.Load().Enabled) return;
            if (respectManualOverride && _manualOverrideActive) return;
            if (!force && _currentLayout == target)
            {
                _selectionVersion++;
                return;
            }
            version = ++_selectionVersion;
        }
        var request = CreateRequest(target, config);
        try
        {
            await _applyGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (_gate)
                {
                    if (version != _selectionVersion) return; // 已被更新选择取代
                    if (requireEnabled && !_store.Load().Enabled) return;
                }
                var result = await _applier.ApplyAsync(request, ct).ConfigureAwait(false);
                lock (_gate)
                {
                    if (version != _selectionVersion) return;
                    if (requireEnabled && !_store.Load().Enabled) return;
                    if (result.Ok) _currentLayout = target;
                }
                if (result.Ok) _log.Info($"布局已切换为 {target}");
                else _log.Warn($"布局切换失败（{target}）：{result.Message}");
            }
            finally
            {
                _applyGate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* 正常取消 */ }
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

    private string? ResolveAutomatic(LayoutConfig? config = null, DateTimeOffset? now = null)
        => LayoutPolicy.ResolveAutomaticTarget(config ?? _store.Load(), _timeline.VirtualState,
            _timeline.CurrentSegment?.StableId, now ?? GetNow());

    private Task ApplyAutomaticAsync(VirtualTimeState state, string? stableId, DateTimeOffset now, bool force = false)
    {
        var config = _store.Load();
        if (!config.Enabled) return Task.CompletedTask;
        var target = LayoutPolicy.ResolveAutomaticTarget(config, state, stableId, now);
        if (target is null) return Task.CompletedTask;

        return ApplyResolvedAsync(target, config, force, default,
            respectManualOverride: true, requireEnabled: true);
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
            _log.Info($"LayoutModule 已订阅 IBellTimeline，Enabled={config.Enabled}，时间规则 tick={_mainTimerEvent is not null}");

            if (config.Enabled) _ = ApplyInitialStateDeferredAsync();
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
            if (_hostLessonsService is not null && _mainTimerEvent is not null && _mainTimerDelegate is not null)
                _mainTimerEvent.RemoveEventHandler(_hostLessonsService, _mainTimerDelegate);
            _hostLessonsService = null;
            _exactTimeService = null;
            _mainTimerEvent = null;
            _mainTimerDelegate = null;
            _exactTimeMethod = null;
            lock (_gate)
            {
                _selectionVersion++;
                _timeRuleActive = false;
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
        _mainTimerEvent = lessonsType.GetEvent("PostMainTimerTicked");
        if (_mainTimerEvent?.EventHandlerType is not { } handlerType)
        {
            _mainTimerEvent = null;
            return;
        }
        _mainTimerDelegate = Delegate.CreateDelegate(handlerType, this, nameof(OnMainTimerTicked));
        if (_mainTimerDelegate is not null) _mainTimerEvent.AddEventHandler(lessons, _mainTimerDelegate);

        var exactType = Type.GetType("ClassIsland.Core.Abstractions.Services.IExactTimeService, ClassIsland.Core");
        if (exactType is null) return;
        _exactTimeService = HostServiceResolver.TryGet(exactType);
        _exactTimeMethod = exactType.GetMethod("GetCurrentLocalDateTime");
    }

    private void OnMainTimerTicked(object? sender, EventArgs e)
    {
        try
        {
            _ = ApplyTimeRulesAsync(GetNow());
        }
        catch (Exception ex)
        {
            _log.Warn($"时间规则 tick 异常：{ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task ApplyTimeRulesAsync(DateTimeOffset now)
    {
        var config = _store.Load();
        if (!config.Enabled || (config.TimeRules.Count == 0 && !_timeRuleActive)) return;
        var scheduled = LayoutPolicy.ResolveTimeRule(config, now);
        string? target;
        lock (_gate)
        {
            if (scheduled is null)
            {
                if (!_timeRuleActive) return;
                _timeRuleActive = false;
                target = LayoutPolicy.ResolveAutomaticTarget(config, _timeline.VirtualState,
                    _timeline.CurrentSegment?.StableId, now);
            }
            else
            {
                _timeRuleActive = true;
                target = scheduled;
            }
            if (string.IsNullOrEmpty(target) || _currentLayout == target) return;
        }

        await ApplyResolvedAsync(target, config, force: false, default,
            respectManualOverride: true, requireEnabled: true).ConfigureAwait(false);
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

    private async Task ApplyInitialStateDeferredAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5)).ConfigureAwait(false);
            long version;
            lock (_gate) version = _selectionVersion;
            if (version != 0) return; // 启动期间已有手动/自动选择
            var config = _store.Load();
            if (!config.Enabled) return;
            var now = GetNow();
            var target = LayoutPolicy.ResolveAutomaticTarget(config, _timeline.VirtualState,
                _timeline.CurrentSegment?.StableId, now);
            if (target is not null)
                await ApplyResolvedAsync(target, config, force: true, default,
                    respectManualOverride: true, requireEnabled: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error($"ApplyInitialStateDeferred 异常：{ex.GetType().Name}: {ex.Message}");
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
                {
                    lock (_gate)
                    {
                        _manualOverrideActive = false;
                        _lastLayoutMoment = moment;
                        _lastLayoutMomentState = _timeline.VirtualState;
                    }
                    var stableId = moment.StableId ?? _timeline.CurrentSegment?.StableId;
                    var target = LayoutPolicy.ResolveAutomaticTarget(config, _timeline.VirtualState,
                        stableId, GetNow());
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
