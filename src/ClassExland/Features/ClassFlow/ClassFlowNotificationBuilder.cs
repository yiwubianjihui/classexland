using ClassExland.Contracts;
using ClassExland.Features.Notifications;
using ClassIsland.Core.Models.Notification;

namespace ClassExland.Features.ClassFlow;

/// <summary>提示的最终取值，不含宿主对象，便于单测。</summary>
public sealed record ClassFlowNotice(
    string Text,
    string MaskText,
    TimeSpan MaskDuration,
    TimeSpan NoticeDuration)
{
    public bool HasMask => MaskDuration > TimeSpan.Zero;
}

/// <summary>
/// 连堂与晚辅导提示的请求构造。抽成独立类是为了能在没有宿主的情况下单测；
/// 遮罩分支会构造 Avalonia 图标对象，只能在 UI 线程调用。
/// </summary>
public static class ClassFlowNotificationBuilder
{
    public static ClassFlowNotice? Plan(ClassFlowSettings settings, BellMomentKind kind)
    {
        var (text, maskText) = kind switch
        {
            BellMomentKind.ConsecutiveContinue => (settings.ConsecutiveText, settings.ConsecutiveMaskText),
            BellMomentKind.TutoringSplit => (settings.TutoringText, settings.TutoringMaskText),
            _ => (null, null)
        };
        if (string.IsNullOrWhiteSpace(text)) return null;

        var notice = TimeSpan.FromSeconds(Math.Clamp(settings.NoticeSeconds, 3, 60));
        var maskSeconds = Math.Clamp(settings.MaskSeconds, 0, 30);
        var hasMask = maskSeconds > 0 && !string.IsNullOrWhiteSpace(maskText);

        return new ClassFlowNotice(
            text.Trim(),
            hasMask ? maskText!.Trim() : "",
            hasMask ? TimeSpan.FromSeconds(maskSeconds) : TimeSpan.Zero,
            notice);
    }

    public static NotificationRequest? Build(ClassFlowSettings settings, BellMomentKind kind)
    {
        var notice = Plan(settings, kind);
        if (notice is null) return null;

        return notice.HasMask
            ? NotificationRequestFactory.MaskedBanner(
                notice.MaskText, notice.Text, notice.MaskDuration, notice.NoticeDuration)
            : NotificationRequestFactory.Banner(notice.Text, notice.NoticeDuration);
    }
}
