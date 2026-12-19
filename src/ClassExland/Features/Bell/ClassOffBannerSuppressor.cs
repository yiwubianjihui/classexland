using HarmonyLib;
using ClassIsland.Core.Models.Notification;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Reflection;

namespace ClassExland.Features.Bell;

/// <summary>
/// 下课后不显示横幅（只保留「课间休息」等遮罩）。
///
/// 宿主内置「上下课提醒」(ClassNotificationProvider) 在下课时通过渠道
/// 77C9F3FB-0A2A-4B22-BDDF-3C333462B2F9 发送一条同时带遮罩与横幅(OverlayContent)的提醒请求。
/// 这里用 Harmony patch 宿主 NotificationHostService.ShowNotification(request, providerGuid, channelGuid, ...)，
/// 把该渠道请求的 OverlayContent 置空：遮罩（课间休息）保持原样由宿主显示，横幅不再出现。
/// 开关关闭、宿主方法不存在或 patch 失败时自动跳过，不影响其它通知。
/// </summary>
public sealed class ClassOffBannerSuppressor : IHostedService, IDisposable
{
    /// <summary>宿主「下课提醒」渠道 GUID（ClassNotificationProvider.OnBreakingChannelId）。</summary>
    internal static readonly Guid BreakingChannelId = Guid.Parse("77C9F3FB-0A2A-4B22-BDDF-3C333462B2F9");

    private const string HarmonyId = "yibianhui.classexland.classoff-banner";

    private static BellSettings? _settings;
    private static ILogger<ClassOffBannerSuppressor>? _staticLogger;

    private readonly BellSettings _bellSettings;
    private readonly ILogger<ClassOffBannerSuppressor> _logger;
    private Harmony? _harmony;
    private MethodBase? _target;
    private bool _patched;

    public ClassOffBannerSuppressor(BellSettings bellSettings, ILogger<ClassOffBannerSuppressor> logger)
    {
        _bellSettings = bellSettings;
        _logger = logger;
        _settings = bellSettings;
        _staticLogger = logger;
    }

    /// <summary>当前是否真的 patch 成功。</summary>
    public static bool IsPatched { get; private set; }

    /// <summary>最近一次 patch 是否失败（供设置页提示降级）。</summary>
    public static bool LastPatchFailed { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_patched) return Task.CompletedTask;
        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("ClassIsland.Services.NotificationHostService", throwOnError: false))
                .FirstOrDefault(t => t != null);
            if (type == null)
            {
                LastPatchFailed = true;
                _logger.LogWarning("未找到宿主 NotificationHostService，无法抑制下课横幅。");
                return Task.CompletedTask;
            }

            _target = type.GetMethod(
                "ShowNotification",
                BindingFlags.Instance | BindingFlags.Public,
                binder: null,
                types: [typeof(NotificationRequest), typeof(Guid), typeof(Guid), typeof(bool), typeof(bool)],
                modifiers: null);
            if (_target == null)
            {
                LastPatchFailed = true;
                _logger.LogWarning("未找到宿主 NotificationHostService.ShowNotification(5 参数)，无法抑制下课横幅。");
                return Task.CompletedTask;
            }

            _harmony = new Harmony(HarmonyId);
            _harmony.Patch(_target, prefix: new HarmonyMethod(typeof(ClassOffBannerSuppressor), nameof(Prefix)));
            _patched = true;
            IsPatched = true;
            LastPatchFailed = false;
            _logger.LogInformation("下课横幅抑制已启用（patch NotificationHostService.ShowNotification）。");
        }
        catch (Exception ex)
        {
            LastPatchFailed = true;
            IsPatched = false;
            _logger.LogWarning(ex, "抑制下课横幅的 Harmony patch 失败，已跳过。");
        }
        return Task.CompletedTask;
    }

    private static void Prefix(NotificationRequest request, Guid providerGuid, Guid channelGuid,
        bool pushNotifications, bool isPlayed)
    {
        try
        {
            if (_settings?.SuppressClassOffBanner != true || request == null) return;
            if (channelGuid != BreakingChannelId && request.ChannelId != BreakingChannelId) return;
            // 只去掉横幅（下一节信息/跑马灯）；遮罩「课间休息」保持原样。
            request.OverlayContent = null;
        }
        catch (Exception ex)
        {
            _staticLogger?.LogDebug(ex, "抑制下课横幅失败，已忽略。");
        }
    }


    public Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_patched && _harmony != null && _target != null)
                _harmony.Unpatch(_target, HarmonyPatchType.Prefix, HarmonyId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "撤销下课横幅抑制 patch 时出现异常，已忽略。");
        }
        finally
        {
            _patched = false;
            IsPatched = false;
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _harmony?.UnpatchAll(HarmonyId);
        _harmony = null;
    }
}
