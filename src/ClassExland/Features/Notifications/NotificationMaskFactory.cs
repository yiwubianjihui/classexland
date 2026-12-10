using ClassIsland.Core.Models.Notification;

namespace ClassExland.Features.Notifications;

/// <summary>
/// 宿主提醒通道的遮罩构造。
///
/// 宿主只有在 <c>MaskContent.Duration &gt; 0</c> 时才会进入遮罩分支，
/// 并在其中处理 <c>OverlayContent</c>；但 <see cref="NotificationContent.Empty"/>
/// 的默认时长是 5 秒，直接拿它当“无遮罩”会铺 5 秒空白蓝底。
/// 这里给一个 1 毫秒的空遮罩：既让宿主进入 overlay 分支，又不会让空蓝底可见。
/// </summary>
public static class NotificationMaskFactory
{
    public static NotificationContent OverlayOnly()
        => new()
        {
            Duration = TimeSpan.FromMilliseconds(1),
            IsSpeechEnabled = false,
            SpeechContent = ""
        };
}
