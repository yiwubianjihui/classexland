using Avalonia.Threading;
using ClassExland.Contracts;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.ClassFlow;

/// <summary>
/// 连堂衔接与晚辅导分段的提示：遮罩大字 + 居中横幅。
/// 不响铃、不切界面、不弹值日——状态由铃声时间轴保持不变。
/// </summary>
[NotificationProviderInfo("3F7B1C9E-2A44-4D8E-9B60-5C1D2E7A4F83", "ClassExland 课堂流程提示", "\uE823",
    "连堂衔接与晚辅导分段处显示一条短提示，不响铃、不切换界面。")]
public sealed class ClassFlowNotificationProvider : NotificationProviderBase
{
    private static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(2);

    private readonly ClassFlowSettingsStore _store;
    private readonly IBellTimeline _bell;
    private readonly ILessonsService _lessonsService;
    private readonly ILogger<ClassFlowNotificationProvider> _logger;

    private NotificationRequest? _active;
    private DateTime _activeCloseAt = DateTime.MinValue;

    public ClassFlowNotificationProvider(
        ClassFlowSettingsStore store,
        IBellTimeline bell,
        ILessonsService lessonsService,
        ILogger<ClassFlowNotificationProvider> logger)
    {
        _store = store;
        _bell = bell;
        _lessonsService = lessonsService;
        _logger = logger;
        try
        {
            _bell.MomentReached += OnMomentReached;
            _lessonsService.PostMainTimerTicked += OnMainTimerTicked;
        }
        catch (Exception ex) { _logger.LogError(ex, "订阅铃声时间轴失败。"); }
    }

    private void OnMainTimerTicked(object? sender, EventArgs e)
    {
        try
        {
            CloseFinished();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "关闭课堂流程提示时出现异常，已忽略。");
        }
    }

    private void OnMomentReached(object? sender, BellMoment moment)
    {
        try
        {
            if (moment is null) return;
            var settings = _store.Load();
            // 遮罩模板会构造 Avalonia 图标对象，只能在 UI 线程构造。
            if (Dispatcher.UIThread.CheckAccess()) ShowCore(settings, moment.Kind);
            else Dispatcher.UIThread.Post(() => ShowCore(settings, moment.Kind));
        }
        catch (Exception ex)
        {
            // 提示失败绝不能影响时间轴推进。
            _logger.LogWarning(ex, "显示课堂流程提示失败，已忽略。");
        }
    }

    private void ShowCore(ClassFlowSettings settings, BellMomentKind kind)
    {
        try
        {
            var request = ClassFlowNotificationBuilder.Build(settings, kind);
            if (request is null) return;

            CancelActive();
            _active = request;
            _activeCloseAt = DateTime.Now + request.MaskContent.Duration
                             + (request.OverlayContent?.Duration ?? TimeSpan.Zero) + CloseGrace;
            ShowNotification(request);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "显示课堂流程提示失败，已忽略。");
        }
    }

    /// <summary>
    /// 显示完主动 Cancel：宿主在「票据被取消但请求没结束」时会把提醒重新排队再播一次，
    /// 只设 Duration 不能保证它真的消失。
    /// </summary>
    private void CloseFinished()
    {
        if (_active is null || DateTime.Now < _activeCloseAt) return;
        CancelActive();
    }

    private void CancelActive()
    {
        var request = _active;
        _active = null;
        if (request is null) return;
        try
        {
            if (Dispatcher.UIThread.CheckAccess()) request.Cancel();
            else Dispatcher.UIThread.Post(() => { try { request.Cancel(); } catch { } });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "关闭上一条课堂流程提示时出现异常，已忽略。");
        }
    }
}
