using ClassExland.Features.Notifications;
using ClassIsland.Core.Models.Notification;

namespace ClassExland.Features.Lucky;

/// <summary>
/// 一次 Lucky 广播的文案与时长计划（纯数据，供单测断言）。
/// 宿主先播遮罩再播横幅，所以 <paramref name="CloseAfter"/> 必须是两段时长之和再加宽限。
/// </summary>
public sealed record LuckyNotice(
    string MaskText,
    string OverlayText,
    TimeSpan MaskDuration,
    TimeSpan OverlayDuration,
    string? SpeechText,
    TimeSpan CloseAfter)
{
    /// <summary>显示完再主动 Cancel 的宽限时间；与旧实现的 CloseGrace 一致。</summary>
    public static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(2);

    /// <summary>默认模板；{names} 会被替换成抽中的人名。</summary>
    public const string DefaultOverlayTemplate = "抽到了：{names}";
}

/// <summary>
/// Lucky 广播的纯逻辑 + 宿主请求构造。
/// <see cref="Plan"/> 不碰任何宿主对象，便于单测；<see cref="Build"/> 必须在 UI 线程调用
/// （双图标遮罩模板会构造 Avalonia 图标对象）。
/// 蓝色底由宿主遮罩容器提供（FluentTheme 的 AccentFillColorDefaultBrush），
/// 这里只走宿主的两图标模板，不裸用 new NotificationContent。
/// </summary>
public static class LuckyNotificationBuilder
{
    /// <summary>
    /// 从 LuckyPicker 文本中抽出人名作为遮罩大字，正文套可配置模板。
    /// </summary>
    public static LuckyNotice Plan(LuckyConfig cfg, string namesText)
    {
        var names = LuckyHistory.ExtractNames(namesText);
        var display = names.Count > 0 ? LuckyHistory.FormatNames(names) : namesText.Trim();

        var template = string.IsNullOrWhiteSpace(cfg.OverlayTemplate)
            ? LuckyNotice.DefaultOverlayTemplate
            : cfg.OverlayTemplate;
        var overlay = template.Replace("{names}", display);

        var maskDuration = TimeSpan.FromSeconds(Math.Max(1, cfg.MaskDurationSeconds));
        var overlayDuration = TimeSpan.FromSeconds(Math.Max(1, cfg.OverlayDurationSeconds));

        return new LuckyNotice(
            display,
            overlay,
            maskDuration,
            overlayDuration,
            cfg.EnableSpeech ? overlay : null,
            maskDuration + overlayDuration + LuckyNotice.CloseGrace);
    }

    /// <summary>只能在 UI 线程调用：遮罩模板会构造 Avalonia 图标对象。</summary>
    public static NotificationRequest Build(LuckyNotice notice)
        => NotificationRequestFactory.MaskedBanner(
            notice.MaskText,
            notice.OverlayText,
            notice.MaskDuration,
            notice.OverlayDuration,
            notice.SpeechText);
}
