using ClassIsland.Core.Models.Notification;
using NotificationSettings = ClassIsland.Shared.Models.Notification.NotificationSettings;

namespace ClassExland.Features.Notifications;

/// <summary>
/// 插件全部通知的统一构造入口。
///
/// 宿主只在 <c>MaskContent.Duration &gt; 0</c> 的分支里播放 <c>OverlayContent</c>，
/// 所以「只要横幅」也必须给一个极短的空遮罩；遮罩文字必须走宿主的 <c>CreateTwoIconsMask</c>
/// 模板，横幅文字必须走 <c>CreateSimpleTextContent</c> 模板——裸
/// <c>new NotificationContent(text)</c> 没有模板键，宿主不会设置 ContentTemplate，文字就不居中。
///
/// 宿主在遮罩阶段会播放提醒音效（<c>isMask &amp;&amp; settings.IsNotificationSoundEnabled</c>），
/// 所以每条请求都带自己的通知设置把音效、涟漪、置顶关掉。
/// </summary>
public static class NotificationRequestFactory
{
    /// <summary>
    /// 插件自己的通知设置。宿主按 通道 → 提供方 → 请求 的顺序取第一个
    /// <c>IsSettingsEnabled</c> 的设置；用户在宿主界面给本提供方开过自定义通知设置时，
    /// 这份设置会被提供方设置顶掉。
    /// </summary>
    public static NotificationSettings Settings(bool speech) => new()
    {
        IsSettingsEnabled = true,
        IsNotificationEnabled = true,
        IsSpeechEnabled = speech,
        IsNotificationEffectEnabled = false,
        IsNotificationSoundEnabled = false,
        NotificationSoundPath = "",
        IsNotificationTopmostEnabled = false
    };

    /// <summary>只有顶部横幅（居中），不显示遮罩文字。<paramref name="speechText"/> 为 null 表示不朗读。</summary>
    public static NotificationRequest Banner(string text, TimeSpan duration, string? speechText = null) => new()
    {
        MaskContent = NotificationMaskFactory.OverlayOnly(),
        OverlayContent = NotificationContent.CreateSimpleTextContent(text, content =>
        {
            content.Duration = duration;
            content.IsSpeechEnabled = speechText is not null;
            content.SpeechContent = speechText ?? "";
        }),
        RequestNotificationSettings = Settings(speechText is not null)
    };

    /// <summary>
    /// 遮罩大字 + 居中横幅。宿主遮罩内容的淡入动画有 0.2 秒延迟，
    /// <paramref name="maskDuration"/> 必须 ≥ 1 秒，否则文字来不及显示。
    /// 只能在 UI 线程调用：遮罩模板会构造 Avalonia 图标对象。
    /// </summary>
    public static NotificationRequest MaskedBanner(string maskText, string overlayText,
        TimeSpan maskDuration, TimeSpan overlayDuration, string? speechText = null) => new()
    {
        // 图标沿用宿主默认：模板会无条件渲染左右两个图标，hasRightIcon 传什么都不起作用。
        MaskContent = NotificationContent.CreateTwoIconsMask(maskText,
            factory: content =>
            {
                content.Duration = maskDuration;
                content.IsSpeechEnabled = speechText is not null;
                content.SpeechContent = speechText ?? "";
            }),
        OverlayContent = NotificationContent.CreateSimpleTextContent(overlayText, content =>
        {
            content.Duration = overlayDuration;
            content.IsSpeechEnabled = speechText is not null;
            content.SpeechContent = speechText ?? "";
        }),
        RequestNotificationSettings = Settings(speechText is not null)
    };
}
