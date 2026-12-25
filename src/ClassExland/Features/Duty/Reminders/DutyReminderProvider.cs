using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using ClassExland.Contracts;
using ClassExland.Features.Bell;
using ClassExland.Features.ClassFlow;
using ClassExland.Features.Duty.Models;
using ClassExland.Features.Duty.Popups;
using ClassExland.Features.Duty.Services;
using Microsoft.Extensions.Logging;
using ClassExland.Features.Notifications;

namespace ClassExland.Features.Duty.Reminders;

/// <summary>
/// 值日与活动提醒：
/// - 收到 BellMomentKind.ClassEnd（At 已含 T_end + D_bell）立即弹值日提醒，不再二次延迟；
/// - 特殊活动开始前 N 分钟提前提示，并附带当前值日名单；
/// - 每条通知显式 Duration、显示完主动 Cancel()、弹新提醒前先关上一条。
/// 时间来自 IBellTimeline 事件 + 宿主主计时器，不自己起定时器、不重写非虚的 StartAsync。
/// </summary>
[NotificationProviderInfo("7C1F5A92-4E63-4D18-B0A7-2F9E6D4C8B31", "ClassExland 值日提醒", "\uE823",
    "下课后弹出值日名单（延迟由 BellModule 统一控制）；特殊活动开始前提前提示并附带值日名单。")]
public sealed class DutyReminderProvider : NotificationProviderBase
{
    private readonly DutySettings _duty;
    private readonly ActivitySettings _activity;
    private readonly DutyService _dutyService;
    private readonly ActivityService _activityService;
    private readonly DutyPopupCoordinator _popup;
    private readonly BellSoundService _sound;
    private readonly IBellTimeline _bell;
    private readonly ILessonsService _lessons;
    private readonly IExactTimeService _time;
    private readonly ClassFlowSettingsStore _flowStore;
    private readonly ILogger<DutyReminderProvider> _logger;

    private readonly HashSet<string> _firedActivityKeys = new();
    private readonly HashSet<string> _firedDutyKeys = new();

    private NotificationRequest? _activeRequest;
    private DateTime _activeRequestCloseAt = DateTime.MinValue;
    private string _deferredDutyKey = "";
    private DateTime _deferredDutyUntil;

    public DutyReminderProvider(
        DutySettings duty,
        ActivitySettings activity,
        DutyService dutyService,
        ActivityService activityService,
        DutyPopupCoordinator popup,
        BellSoundService sound,
        IBellTimeline bell,
        ILessonsService lessons,
        IExactTimeService time,
        ClassFlowSettingsStore flowStore,
        ILogger<DutyReminderProvider> logger)
    {
        _duty = duty;
        _activity = activity;
        _dutyService = dutyService;
        _activityService = activityService;
        _popup = popup;
        _sound = sound;
        _bell = bell;
        _lessons = lessons;
        _time = time;
        _flowStore = flowStore;
        _logger = logger;

        try
        {
            _bell.MomentReached += OnMomentReached;
            _lessons.PostMainTimerTicked += OnPostMainTimerTicked;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "订阅铃声时间轴失败。");
        }
    }

    private void OnMomentReached(object? sender, BellMoment moment)
    {
        try
        {
            if (moment == null) return;
            switch (moment.Kind)
            {
                case BellMomentKind.ClassEnd:
                    // 以 Bell 为唯一时间真相源：moment.At 已含 T_end + D_bell，直接触发，不再二次延迟。
                    if (DutyFeaturePolicy.CanShowClassEndReminder(_duty))
                    {
                        var key = DutyReminderKeys.Create(moment);
                        if (!_firedDutyKeys.Contains(key))
                        {
                            if (DutyReminderDeferral.TryGetDeferUntil(_duty.DeferReminderWindows, moment.At.LocalDateTime, out var deferUntil))
                            {
                                // 落在延后窗口（如眼保健操 15:10-15:15）：先记下，等窗口结束再弹。
                                _deferredDutyKey = key;
                                _deferredDutyUntil = deferUntil;
                                _logger.LogInformation("值日提醒落在延后窗口内，将推迟到 {DeferUntil:HH:mm:ss}", deferUntil);
                            }
                            else if (_firedDutyKeys.Add(key))
                            {
                                TrimFiredDutyKeys(moment.At.LocalDateTime);
                                ShowDutyReminder(moment.At);
                            }
                        }
                    }
                    break;

                case BellMomentKind.PrepareBell:
                case BellMomentKind.ClassOnNotice:
                    // 期间又进入上课：关闭可能仍在显示的下课值日提醒。
                    _deferredDutyKey = "";
                    CloseActive();
                    _popup.Close();
                    break;

                case BellMomentKind.ConsecutiveContinue:
                case BellMomentKind.TutoringSplit:
                    // 连堂衔接与晚辅导分段不放学，上一节课的值日提醒不该继续挂在屏幕上。
                    if (_flowStore.Load().SuppressDutyReminder)
                    {
                        _deferredDutyKey = "";
                        CloseActive();
                        _popup.Close();
                    }
                    break;

                case BellMomentKind.ActivityAdvanceNotice:
                    ShowActivityReminder(moment.Subject);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "处理铃声时刻时出现异常。");
        }
    }

    private void OnPostMainTimerTicked(object? sender, EventArgs e)
    {
        try
        {
            CloseFinishedReminder();

            if (!DutyFeaturePolicy.CanShowDutyReminder(_duty))
                _popup.Close();

            var now = _time.GetCurrentLocalDateTime();
            // 延后窗口到期（如 15:15 眼保健操结束）：补弹之前被推迟的值日提醒。
            if (!string.IsNullOrEmpty(_deferredDutyKey) && now >= _deferredDutyUntil)
            {
                var dueKey = _deferredDutyKey;
                _deferredDutyKey = "";
                if (DutyFeaturePolicy.CanShowClassEndReminder(_duty) && _firedDutyKeys.Add(dueKey))
                {
                    TrimFiredDutyKeys(now);
                    ShowDutyReminder(new DateTimeOffset(now));
                }
            }
            CheckActivityReminders(now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "检查值日/活动提醒时出现异常。");
        }
    }

    /// <summary>
    /// 若 BellModule 未发出 ActivityAdvanceNotice，则在宿主主计时器上按活动配置检查提醒。
    /// 开启提前提醒时提前 N 分钟；关闭时仍在 reminderTimes 准点提醒。
    /// 不另起定时器；用“日期+活动+时点”去重，避免与事件触发重复弹窗。
    /// </summary>
    private void CheckActivityReminders(DateTime now)
    {
        foreach (var activity in _activity.Activities.Where(a => a.Enabled))
        {
            if (activity.SchoolDaysOnly && now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            if (!_activityService.IsWeekConfirmed(activity, now)) continue;

            foreach (var reminderTime in activity.ReminderTimes)
            {
                var fireAt = ActivitySettings.GetFireAt(now, reminderTime, _activity.EnableAdvanceNotice, _activity.AdvanceMinutes);
                var elapsed = now - fireAt;
                if (elapsed < TimeSpan.Zero || elapsed > TimeSpan.FromSeconds(90)) continue;

                var key = $"{activity.Id}|{now:yyyy-MM-dd}|{reminderTime:hh\\:mm}";
                if (_firedActivityKeys.Contains(key)) continue;
                _firedActivityKeys.Add(key);
                TrimFiredKeys(now);
                ShowActivityReminder(activity.Name);
            }
        }
    }

    private void TrimFiredKeys(DateTime now)
    {
        if (_firedActivityKeys.Count < 200) return;
        var prefix = now.Date.ToString("yyyy-MM-dd");
        _firedActivityKeys.RemoveWhere(k => !k.Contains(prefix, StringComparison.Ordinal));
    }

    private void TrimFiredDutyKeys(DateTime now)
    {
        if (_firedDutyKeys.Count < 200) return;
        var prefix = now.Date.ToString("yyyy-MM-dd");
        _firedDutyKeys.RemoveWhere(k => !k.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>显示下课后值日提醒（供设置页“测试提醒”直接调用）。</summary>
    public void ShowDutyReminder(DateTimeOffset? at = null)
    {
        try
        {
            if (!DutyFeaturePolicy.CanShowDutyReminder(_duty))
            {
                _popup.Close();
                return;
            }

            var now = at ?? new DateTimeOffset(_time.GetCurrentLocalDateTime());
            var current = _dutyService.CurrentAt(now);
            var items = current?.Items.Where(item => item.RemindEnabled).ToList()
                        ?? new List<DutyItemView>();
            var view = current is null
                ? new DutyView("值日", DateOnly.FromDateTime(now.LocalDateTime), items)
                : new DutyView(current.SlotLabel, current.Date, items);
            var dutyText = _dutyService.GetDutyText(now.LocalDateTime);
            if (string.IsNullOrWhiteSpace(dutyText)) dutyText = "暂无安排";
            var body = DutyReminderText.BuildBody(_duty, dutyText);
            CloseActive();
            _popup.Close();
            _popup.Show(view, body, DutyReminderText.ResolveTitle(_duty));
            // 值日提醒音效：与预备铃共用同一个音效库（builtin:名称 / 配置目录相对路径 / 绝对路径）。
            // 弹出值日卡片的同时播放，设置页「测试值日提醒」也会响。
            if (_duty.EnableReminderSound)
                _sound.PlayConfigured(_duty.ReminderSoundPath, _duty.ReminderSoundVolume, "值日提醒音效");
            // 只补语音、不显示横幅：宿主在 Duration <= 0 时不播横幅，语音也不触发，
            // 所以这条请求目前实际不会出声；修它要给横幅正时长（会与右下角弹窗重叠），留待定夺。
            if (_duty.EnableTtsSpeech)
            {
                ShowNotification(new NotificationRequest
                {
                    MaskContent = NotificationMaskFactory.OverlayOnly(),
                    OverlayContent = new NotificationContent("")
                    {
                        Duration = TimeSpan.Zero,
                        IsSpeechEnabled = true,
                        SpeechContent = dutyText
                    }
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "弹出值日提醒失败。");
        }
    }

    /// <summary>显示特殊活动提醒，并附带当前值日名单。</summary>
    public void ShowActivityReminder(string? activityNameOrSubject)
    {
        try
        {
            var activity = _activity.Activities.FirstOrDefault(a => a.Enabled && a.Name == activityNameOrSubject)
                           ?? _activity.Activities.FirstOrDefault(a => a.Enabled);
            if (activity == null) return;

            var now = _time.GetCurrentLocalDateTime();
            var names = _activityService.GetNamesText(activity, now);
            if (string.IsNullOrWhiteSpace(names)) names = "（今日暂无名单）";

            var body = activity.MessageTemplate.Contains("{names}", StringComparison.Ordinal)
                ? activity.MessageTemplate.Replace("{names}", names)
                : $"{activity.MessageTemplate}\n{names}";

            if (activity.IncludeDutyNames)
            {
                var dutyText = _dutyService.GetDutyText(now);
                body += "\n今日值日：" + (string.IsNullOrWhiteSpace(dutyText) ? "暂无安排" : dutyText);
            }

            var duration = TimeSpan.FromSeconds(_duty.OverlayDurationSeconds);
            var request = NotificationRequestFactory.Banner(
                body,
                duration,
                _duty.EnableTtsSpeech ? names : null);
            Show(request, duration + TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "弹出活动提醒失败。");
        }
    }

    private void Show(NotificationRequest request, TimeSpan displayWindow)
    {
        CloseActive();
        _popup.Close();
        _activeRequest = request;
        _activeRequestCloseAt = DateTime.Now + displayWindow;
        ShowNotification(request);
    }

    private void CloseFinishedReminder()
    {
        if (_activeRequest == null || DateTime.Now < _activeRequestCloseAt) return;
        CloseActive();
    }

    private void CloseActive()
    {
        var request = _activeRequest;
        _activeRequest = null;
        if (request == null) return;
        try
        {
            request.Cancel();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "关闭上一条提醒时出现异常。");
        }
    }
}

public static class DutyReminderKeys
{
    public static string Create(BellMoment moment)
        => $"{moment.At.LocalDateTime:yyyy-MM-dd}|{moment.StableId ?? moment.TimeLayoutItemId}";
}
