using ClassExland.Contracts;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Enums;
using ClassIsland.Shared.Models.Profile;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.Bell;

/// <summary>时间轴启动、空状态重试与休眠恢复的纯逻辑判定。</summary>
public static class BellTimelineReconciliationPolicy
{
    public static readonly TimeSpan ResumeGap = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan NoneRetryInterval = TimeSpan.FromSeconds(1);
    /// <summary>事件到期超过该延迟视为陈旧：只推进状态，不补声音/通知（主计时器卡顿或休眠恢复）。</summary>
    public static readonly TimeSpan MaxRealtimeLatency = TimeSpan.FromSeconds(5);

    /// <summary>判断一条已到期事件是否已超出实时窗口（&gt; <see cref="MaxRealtimeLatency"/>）。</summary>
    public static bool IsStale(DateTimeOffset now, DateTimeOffset at) =>
        now - at > MaxRealtimeLatency;

    public static bool ShouldReconcile(
        bool initialized,
        bool requested,
        VirtualTimeState state,
        bool hasMoments,
        DateTimeOffset now,
        DateTimeOffset lastAttempt,
        DateTimeOffset lastTick)
    {
        if (!initialized || requested) return true;
        if (lastTick != default && now - lastTick >= ResumeGap) return true;
        // 有完整时间轴时，首节课前的 None 是合法状态，不能每秒把它当重试而对账掉预告。
        return state == VirtualTimeState.None && !hasMoments &&
               (lastAttempt == default || now - lastAttempt >= NoneRetryInterval);
    }
}

/// <summary>
/// 唯一时间真相源：从宿主课表构建当天预备铃事件流，维护虚拟状态并为其他模块提供事件。
/// 不重写非虚的 StartAsync/StopAsync 之外的定时器机制——这里自身是 IHostedService，
/// 计时完全依赖 ILessonsService.PostMainTimerTicked。
/// </summary>
public sealed class BellTimelineService : IBellTimeline, IBellStateController, IHostedService
{
    private readonly ILessonsService _lessonsService;
    private readonly IExactTimeService _exactTime;
    private readonly BellSettings _settings;
    private readonly BellSoundService _sound;
    private readonly ClassFlow.ClassFlowSettingsStore _flowStore;
    private readonly ILogger<BellTimelineService> _logger;

    private IReadOnlyList<BellMoment> _moments = Array.Empty<BellMoment>();
    private IReadOnlyList<TimelineSegment> _segments = Array.Empty<TimelineSegment>();
    private readonly HashSet<string> _fired = new();
    private DateTime _scheduleDate = DateTime.MinValue;
    private string? _scheduleSignature;
    private string _lastClassSlotId = "";
    private bool _initialized;
    private bool _subscribed;
    private bool _reconcileRequested;
    private DateTimeOffset _lastTickAt;
    private DateTimeOffset _lastStateReconcileAt;

    private VirtualTimeState _virtualState = VirtualTimeState.None;
    private VirtualTimeState? _forcedState;
    private readonly object _stateLock = new();

    public BellTimelineService(
        ILessonsService lessonsService,
        IExactTimeService exactTime,
        BellSettings settings,
        BellSoundService sound,
        ClassFlow.ClassFlowSettingsStore flowStore,
        ILogger<BellTimelineService> logger)
    {
        _lessonsService = lessonsService;
        _exactTime = exactTime;
        _settings = settings;
        _sound = sound;
        _flowStore = flowStore;
        _logger = logger;
    }

    public VirtualTimeState VirtualState
    {
        get
        {
            lock (_stateLock) return _forcedState ?? _virtualState;
        }
    }

    public BellMoment? Current { get; private set; }

    public DateTimeOffset? NextBellAt { get; private set; }

    /// <summary>下一条实际预备铃；布局模块据此提前切换，不依赖可能被裁剪的预告时刻。</summary>
    public BellMoment? NextPrepareBell { get; private set; }

    public IReadOnlyList<TimelineSegment> Segments => _segments;

    public TimelineSegment? CurrentSegment { get; private set; }

    public event EventHandler<BellMoment>? MomentReached;

    public event EventHandler<VirtualTimeState>? VirtualStateChanged;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!_subscribed)
            {
                _lessonsService.PostMainTimerTicked += OnMainTimerTicked;
                _subscribed = true;
            }
            _initialized = false;
            _lastTickAt = default;
            _reconcileRequested = true;
            // 宿主课表此时通常已经加载完成；立即对账，不再等第一次 tick。
            OnMainTimerTicked(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "订阅主计时器失败，预备铃时间轴将不工作。");
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_subscribed) _lessonsService.PostMainTimerTicked -= OnMainTimerTicked;
            _subscribed = false;
            _lastTickAt = default;
            _reconcileRequested = true;
        }
        catch
        {
            // 关闭阶段忽略异常。
        }
        return Task.CompletedTask;
    }

    /// <summary>配置变更后调用：下一个 tick 强制重建当天时间轴。</summary>
    public void InvalidateSchedule()
    {
        _scheduleSignature = null;
        _reconcileRequested = true;
        lock (_stateLock) _forcedState = null;
    }

    /// <summary>
    /// CLI 反射入口（单参数重载）：由于 Bridge 的 TryInvokeAsync 只传 1 个参数，必须保留此重载。
    /// </summary>
    public Task SetVirtualStateAsync(VirtualTimeState state) => SetVirtualStateAsync(state, CancellationToken.None);

    /// <summary>
    /// 强制覆盖虚拟状态。传入 None 表示清除覆盖、恢复时间轴真实状态。
    /// </summary>
    public Task SetVirtualStateAsync(VirtualTimeState state, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled(ct);
        try
        {
            VirtualTimeState previous, current;
            lock (_stateLock)
            {
                previous = _forcedState ?? _virtualState;
                _forcedState = state == VirtualTimeState.None ? null : state;
                current = _forcedState ?? _virtualState;
            }
            if (previous != current) SafeRaise(VirtualStateChanged, current);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "强制设置虚拟状态失败，已忽略。");
        }
        return Task.CompletedTask;
    }

    /// <summary>供 HarmonyPatcher 调用：返回希望宿主呈现的状态；null 表示不覆盖。</summary>
    public TimeState? GetHostOverride()
    {
        if (!_settings.EnableBell) return null;
        return VirtualState switch
        {
            VirtualTimeState.None => null,
            VirtualTimeState.PrepareOnClass => TimeState.PrepareOnClass,
            VirtualTimeState.OnClass => TimeState.OnClass,
            VirtualTimeState.Breaking => TimeState.Breaking,
            VirtualTimeState.AfterSchool => TimeState.AfterSchool,
            _ => null
        };
    }

    private void OnMainTimerTicked(object? sender, EventArgs e)
    {
        try
        {
            var now = ToOffset(_exactTime.GetCurrentLocalDateTime());
            if (_lastTickAt != default &&
                now - _lastTickAt >= BellTimelineReconciliationPolicy.ResumeGap)
            {
                // 休眠恢复后的第一个 tick 只对账，不补发同一天已经错过的历史事件。
                _reconcileRequested = true;
            }
            _lastTickAt = now;

            EnsureSchedule(now);
            UpdateCurrentSegment(now);
            UpdateNext(now);

            if (!_settings.EnableBell)
            {
                if (_reconcileRequested || VirtualState == VirtualTimeState.None)
                    ReconcileState(now);
                return;
            }

            if (BellTimelineReconciliationPolicy.ShouldReconcile(
                    _initialized, _reconcileRequested, _virtualState, _moments.Count > 0,
                    now, _lastStateReconcileAt, _lastTickAt))
            {
                ReconcileState(now);
            }
            else
            {
                FireDue(now);
            }
        }
        catch (Exception ex)
        {
            // 插件回调抛异常会导致 ClassIsland 自动禁用插件，必须兜住。
            _logger.LogWarning(ex, "推进预备铃时间轴时出现异常，已忽略。");
        }
    }

    private void EnsureSchedule(DateTimeOffset now)
    {
        var plan = _lessonsService.CurrentClassPlan;
        var layout = plan?.TimeLayout;
        var signature = BuildSignature(plan);

        // 即使当前无课表也按签名缓存空时间轴；每秒仍会读取宿主并比较签名，
        // 课表稍后加载完成时能立即重建，同时避免无课表时反复清空状态。
        if (_scheduleDate == now.Date && signature == _scheduleSignature)
            return;

        // 日期与签名要等时间轴构建成功后才提交（CommitSchedule）：提前提交时，Build 抛异常
        // 会让后续每一拍都被「签名没变」挡掉，时间轴卡在坏状态，只能改课表或重启宿主才恢复。
        _reconcileRequested = true;
        _fired.Clear();
        Current = null;

        if (layout == null)
        {
            _moments = Array.Empty<BellMoment>();
            _segments = Array.Empty<TimelineSegment>();
            CurrentSegment = null;
            _lastClassSlotId = "";
            CommitSchedule(now, signature);
            return;
        }

        var slots = new List<BellSlot>();
        var segments = new List<TimelineSegment>();
        var layoutId = plan!.TimeLayoutId;
        var classIndex = 0;
        for (var index = 0; index < layout.Layouts.Count; index++)
        {
            var item = layout.Layouts[index];
            if (item.TimeType is not (0 or 1)) continue;

            var key = BellProfileWriter.MakeSlotKey(layoutId, item);
            var attached = item.GetAttachedObject<BellSlotSettings>(BellConstants.SlotAttachedGuid);
            // 档案编辑器里可以关掉这项附加设置，关掉就当作没配置，回退到 bell.json / 默认值。
            // 三种情况：
            //   · 档案里有这一项且启用 → 用档案里的提前量；
            //   · 档案里有这一项但被关掉 → 这一节不响预备铃（NoPrep）；
            //   · 档案里没有这一项 → 回退到 bell.json（可能再回退默认值）。
            var prep = attached is null
                ? _settings.GetPrep(key)
                : (attached.IsAttachSettingsEnabled ? attached.PrepSeconds : BellSettings.NoPrep);

            // 模式：档案附加设置优先，其次 bell.json 的单节覆盖，最后全局默认。
            var mode = attached?.PrepMode
                       ?? _settings.Slots.FirstOrDefault(s => s.Id == key)?.PrepMode
                       ?? _settings.DefaultPrepMode;

            // TimeLayoutItem 没有 GUID；用档案 ID + 原始槽位序号，避免改作息时间后锚点失效。
            var kind = item.TimeType == 0 ? BellSlotKind.Class : BellSlotKind.Break;
            if (kind == BellSlotKind.Class) classIndex++;
            var stableId = $"{(kind == BellSlotKind.Class ? "class" : "break")}:{layoutId:D}|slot:{index}";
            slots.Add(new BellSlot(
                key,
                item.StartTime,
                item.EndTime,
                kind,
                prep,
                null,
                mode,
                stableId,
                kind == BellSlotKind.Class ? classIndex : 0,
                kind == BellSlotKind.Break ? item.BreakName : null));

            segments.Add(new TimelineSegment(
                kind == BellSlotKind.Class ? VirtualTimeState.OnClass : VirtualTimeState.Breaking,
                stableId,
                new DateTimeOffset(now.DateTime.Date.Add(item.StartTime), now.Offset),
                new DateTimeOffset(now.DateTime.Date.Add(item.EndTime), now.Offset),
                null));
        }

        _segments = segments;
        // 存最后一节课的完整槽位键（{档案}|{开始}|{结束}）。旧实现只记开始时刻、再拿
        // "|{开始}" 去 EndsWith，而键的末段是结束时刻，于是永远判不出「最后一节」，
        // 放学后状态一直停在课间。
        _lastClassSlotId = BellTimelineCalculator.LastClassSlotId(slots);

        // 连堂/晚辅导按「星期 + 第几节」配置，与时间表解耦；同一份作息在不同星期可以有不同结构。
        var flow = _flowStore.Load();
        var weekday = plan.TimeRule.WeekDay;
        var options = _settings.ToOptions() with
        {
            ConsecutiveResolver = index => flow.IsConsecutive(weekday, index),
            TutoringSplitResolver = index => flow.GetTutoringSplit(weekday, index)
        };

        _moments = BellTimelineCalculator.Build(slots, options, now);
        CommitSchedule(now, signature);

        _logger.LogInformation("已重建今日预备铃时间轴，共 {Count} 个事件。", _moments.Count);
    }

    /// <summary>时间轴构建成功后才提交日期与签名；构建抛异常时下一拍仍会重试。</summary>
    private void CommitSchedule(DateTimeOffset now, string signature)
    {
        _scheduleDate = now.Date;
        _scheduleSignature = signature;
    }

    private string BuildSignature(ClassPlan? plan)
    {
        if (plan == null) return "null";
        var changed = string.Join(",", plan.Classes.Select(c => c.IsChangedClass ? "1" : "0"));
        // 临时调课会写入 ClassPlan.AttachedObjects；把这些键纳入签名，一旦变化立即重算。
        var attachedKeys = string.Join(",", plan.AttachedObjects.Keys.OrderBy(k => k).Select(k => k.ToString("D")));

        // 每节课的提前量也要进签名：用户在档案编辑器里直接改附加设置时，
        // 课表本身的 Name/TimeLayoutId 都不变，只有这里的值会变。
        // 不纳入的话要重启宿主才会按新值响铃。
        var layouts = plan.TimeLayout?.Layouts;
        var layoutSignature = layouts is null
            ? ""
            : string.Join(",", layouts.Select(i => $"{(int)i.TimeType}:{i.StartTime:c}:{i.EndTime:c}:{i.BreakName}"));
        var preps = layouts is null
            ? ""
            : string.Join(",", layouts
                .Where(i => i.TimeType is 0 or 1)
                .Select(i =>
                {
                    var attached = i.GetAttachedObject<BellSlotSettings>(BellConstants.SlotAttachedGuid);
                    return attached is null
                        ? "none"
                        : !attached.IsAttachSettingsEnabled
                            ? "off"
                            : $"{attached.PrepSeconds}/{(attached.PrepMode?.ToString() ?? "g")}";
                }));

        // 全局默认模式与规则进签名：切 Fixed/ByBreak/Off 或改规则后，下一个 tick 立即重算。
        var globalMode = _settings.DefaultPrepMode;
        var ruleSig = string.Join(",", _settings.BreakPrepRules.Select(r => $"{r.BreakMinutes}:{r.PrepSeconds}"));
        var tenMinutePreNotice = _settings.EnablePreNoticeFor10MinuteBreaks;

        return $"{plan.Name}|{plan.TimeLayoutId}|{plan.IsOverlay}|{plan.OverlaySourceId}|{changed}|{attachedKeys}|{layoutSignature}|{preps}|{globalMode}|{ruleSig}|{tenMinutePreNotice}|{FlowSignature(plan.TimeRule.WeekDay)}";
    }

    /// <summary>改 class-flow.json 后下一个 tick 就要重建时间线，不需要重启宿主。</summary>
    private string FlowSignature(int weekday)
    {
        var flow = _flowStore.Load();
        var links = string.Join(",", flow.ConsecutiveLinks
            .Where(l => l.Weekday == weekday)
            .OrderBy(l => l.ClassIndex)
            .Select(l => l.ClassIndex));
        var blocks = string.Join(",", flow.TutoringBlocks
            .Where(b => b.Weekday == weekday)
            .OrderBy(b => b.ClassIndex)
            .Select(b => $"{b.ClassIndex}@{b.SplitTime}"));
        return $"{flow.Enabled}/{flow.ConsecutiveEnabled}/{flow.TutoringEnabled}/{links}/{blocks}";
    }

    /// <summary>
    /// 启动、热重载或休眠恢复后，用已经过去的时点直接推导当前状态，不补发历史铃声。
    /// </summary>
    private void ReconcileState(DateTimeOffset now)
    {
        _initialized = true;
        _reconcileRequested = false;
        _lastStateReconcileAt = now;
        SeedStateFromHistory(now);
    }

    /// <summary>
    /// 用"已经过去的时点"直接推导当前状态。没有过去时点（包括无课表）时恢复 None，
    /// 避免保留昨天或上一个课表的虚拟状态。
    /// </summary>
    private void SeedStateFromHistory(DateTimeOffset now)
    {
        var state = VirtualTimeState.None;
        BellMoment? last = null;
        foreach (var moment in _moments.OrderBy(m => m.At))
        {
            if (moment.At > now) break;
            last = moment;
            _fired.Add(Key(moment));
            switch (moment.Kind)
            {
                case BellMomentKind.PrepareBell:
                    state = VirtualTimeState.PrepareOnClass;
                    break;
                case BellMomentKind.ClassPrepare:
                    // 无预备铃的课：提前 60 秒静默切界面，与预备铃同样进入 PrepareOnClass。
                    state = VirtualTimeState.PrepareOnClass;
                    break;
                case BellMomentKind.ClassOnNotice:
                    state = VirtualTimeState.OnClass;
                    break;
                case BellMomentKind.ClassEnd:
                    state = IsLastClass(moment.TimeLayoutItemId)
                        ? VirtualTimeState.AfterSchool
                        : VirtualTimeState.Breaking;
                    break;
                // 预告只提醒，不切换状态。
            }
        }

        VirtualTimeState previous, current;
        lock (_stateLock)
        {
            previous = _forcedState ?? _virtualState;
            if (_moments.Count == 0) _forcedState = null;
            _virtualState = state;
            current = _forcedState ?? _virtualState;
        }

        // 最近一次已过去的时点仍要如实上报（cex status 的 currentMoment 依赖它）。
        Current = last;

        if (previous != current)
        {
            _logger.LogInformation("按历史时点推导当前状态：{Previous} -> {Current}", previous, current);
            SafeRaise(VirtualStateChanged, current);
        }
    }

    private void FireDue(DateTimeOffset now)
    {
        // 一次推进所有到期事件：主计时器卡顿几秒后，若每 tick 只补一条，
        // 铃声会按 tick 间隔连续拖后。逐条按时间顺序更新状态，
        // 只有仍在实时窗口（MaxRealtimeLatency）内的才补声音/通知，
        // 更早的陈旧事件只推进状态（仍然记入 _fired），让界面跟上但不补铃。
        var due = _moments
            .Where(m => !_fired.Contains(Key(m)) && m.At <= now)
            .OrderBy(m => m.At)
            .ToList();
        foreach (var moment in due)
        {
            Fire(moment, BellTimelineReconciliationPolicy.IsStale(now, moment.At));
        }
    }

    /// <summary>
    /// 推进一条事件。<paramref name="stale"/> 为 true（到期已超过实时窗口）时
    /// 只更新状态并发 VirtualStateChanged，不播声音、不发 MomentReached。
    /// </summary>
    private void Fire(BellMoment moment, bool stale = false)
    {
        var key = Key(moment);
        if (!_fired.Add(key)) return;

        Current = moment;

        var newRealState = _virtualState;
        switch (moment.Kind)
        {
            case BellMomentKind.PreClassNotice:
                // 独立提示音：开关、路径由 bell-options.json 的 PreNoticeSound* 控制，
                // 不切状态、不影响通知文案。
                if (!stale) _sound.PlayPreNotice();
                break;
            case BellMomentKind.PrepareBell:
                newRealState = VirtualTimeState.PrepareOnClass;
                if (!stale) _sound.PlayBell();
                break;
            case BellMomentKind.ClassPrepare:
                // 无预备铃的课：提前 60 秒静默切界面，不响铃、不发通知。
                newRealState = VirtualTimeState.PrepareOnClass;
                break;
            case BellMomentKind.ClassOnNotice:
                // 无预备铃的节次没有 PrepareBell，靠正式上课事件把界面切到上课态，
                // 同时触发 VirtualStateChanged → 布局模块取消上一节遗留的下课任务。
                // 有预备铃的节次此时是 PrepareOnClass，正式上课后转为 OnClass。
                newRealState = VirtualTimeState.OnClass;
                break;
            case BellMomentKind.ClassEnd:
                newRealState = IsLastClass(moment.TimeLayoutItemId)
                    ? VirtualTimeState.AfterSchool
                    : VirtualTimeState.Breaking;
                break;
            // 预告只提醒，不切换状态。
        }

        VirtualTimeState previous, current;
        lock (_stateLock)
        {
            previous = _forcedState ?? _virtualState;
            _virtualState = newRealState;
            current = _forcedState ?? _virtualState;
        }

        // 陈旧事件不补铃声/通知，只让布局通过 VirtualStateChanged 跟上。
        if (!stale) SafeRaise(MomentReached, moment);
        if (previous != current) SafeRaise(VirtualStateChanged, current);
    }

    private bool IsLastClass(string slotKey)
        => BellTimelineCalculator.IsLastClassSlot(_lastClassSlotId, slotKey);

    private void UpdateCurrentSegment(DateTimeOffset now) =>
        CurrentSegment = _segments.FirstOrDefault(s => s.Start <= now && now < s.End);

    private void UpdateNext(DateTimeOffset now)
    {
        NextBellAt = BellTimelineCalculator.NextAfter(_moments, now)?.At;
        NextPrepareBell = _moments
            .Where(m => m.Kind == BellMomentKind.PrepareBell && m.At > now)
            .OrderBy(m => m.At)
            .FirstOrDefault();
    }

    private static string Key(BellMoment moment) =>
        $"{moment.At:O}|{(int)moment.Kind}|{moment.TimeLayoutItemId}";

    private static DateTimeOffset ToOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Local));

    private void SafeRaise<T>(EventHandler<T>? handler, T arg)
    {
        if (handler == null) return;
        foreach (var subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<T>)subscriber)(this, arg);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "预备铃事件处理器抛出异常，已隔离。");
            }
        }
    }
}
