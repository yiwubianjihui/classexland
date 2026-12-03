using ClassExland.Contracts;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using Microsoft.Extensions.Logging;
using ClassExland.Features.Notifications;

namespace ClassExland.Features.ClassFlow;

/// <summary>
/// 连堂衔接与晚辅导分段的短提示。
/// 只发一条不遮罩的浮层，不响铃、不切界面、不弹值日——状态由铃声时间轴保持不变。
/// </summary>
[NotificationProviderInfo("3F7B1C9E-2A44-4D8E-9B60-5C1D2E7A4F83", "ClassExland 课堂流程提示", "\uE823",
    "连堂衔接与晚辅导分段处显示一条短提示，不遮罩、不切换界面。")]
public sealed class ClassFlowNotificationProvider : NotificationProviderBase
{
    private readonly ClassFlowSettingsStore _store;
    private readonly IBellTimeline _bell;
    private readonly ILogger<ClassFlowNotificationProvider> _logger;

    public ClassFlowNotificationProvider(
        ClassFlowSettingsStore store,
        IBellTimeline bell,
        ILogger<ClassFlowNotificationProvider> logger)
    {
        _store = store;
        _bell = bell;
        _logger = logger;
        try { _bell.MomentReached += OnMomentReached; }
        catch (Exception ex) { _logger.LogError(ex, "订阅铃声时间轴失败。"); }
    }

    private void OnMomentReached(object? sender, BellMoment moment)
    {
        try
        {
            if (moment is null) return;
            string? text = moment.Kind switch
            {
                BellMomentKind.ConsecutiveContinue => _store.Load().ConsecutiveText,
                BellMomentKind.TutoringSplit => _store.Load().TutoringText,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(text)) return;
            var seconds = Math.Clamp(_store.Load().NoticeSeconds, 3, 60);
            ShowNotification(new NotificationRequest
            {
                MaskContent = NotificationMaskFactory.OverlayOnly(),
                OverlayContent = new NotificationContent(text.Trim())
                {
                    Duration = TimeSpan.FromSeconds(seconds)
                }
            });
        }
        catch (Exception ex)
        {
            // 提示失败绝不能影响时间轴推进。
            _logger.LogWarning(ex, "显示课堂流程提示失败，已忽略。");
        }
    }
}
