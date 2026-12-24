using ClassExland.Features.Notifications;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.Layout;

/// <summary>
/// 晚间食最后 5 分钟的提醒通道：3 分钟 / 1 分钟 / 30 秒各弹一条「蓝色横幅」。
/// 复用与小预备铃相同的 NotificationRequestFactory.Banner（无音效、无全屏强调、无语音），
/// 只显示「还剩 3 分钟」这类文字，不加提示语。
/// </summary>
[NotificationProviderInfo("6D4A9E21-5B8C-4F37-A2D1-9E6B3C8F4A72", "ClassExland 晚间食倒计时",
    "\uE823", "晚间食最后 5 分钟的 3 分钟 / 1 分钟 / 30 秒提示（无音效、无强调特效）。")]
public sealed class DinnerCountdownNotifier : NotificationProviderBase
{
    private readonly ILogger<DinnerCountdownNotifier> _logger;
    private NotificationRequest? _active;

    public DinnerCountdownNotifier(ILogger<DinnerCountdownNotifier> logger)
    {
        _logger = logger;
    }

    /// <summary>弹出一条只含文字的蓝色横幅通知（默认 5 秒，无语音、无音效、无全屏特效）。</summary>
    public void ShowMask(string text, double seconds = 5)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var previous = _active;
            _active = null;
            try { previous?.Cancel(); } catch { /* 旧横幅已结束 */ }
            var request = NotificationRequestFactory.Banner(text, TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 30)));
            _active = request;
            ShowNotification(request);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "显示晚间食提示失败，已忽略。");
        }
    }
}
