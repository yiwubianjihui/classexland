using ClassExland.Contracts;
using ClassIsland.Core.Extensions.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Bell;

/// <summary>
/// BellModule 的注册入口，由 Plugin.Initialize 调用 services.AddBell()。
/// </summary>
public static class BellRegistration
{
    public static IServiceCollection AddBell(this IServiceCollection services)
    {
        services.AddSingleton<BellSettings>();
        services.AddSingleton<BellProfileWriter>();
        services.AddSingleton<BellSoundService>();

        // 下课横幅抑制：patch 宿主通知入口，去掉宿主「下课提醒」的 OverlayContent，保留课间休息遮罩。
        services.AddSingleton<ClassOffBannerSuppressor>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<ClassOffBannerSuppressor>());

        // 同一实例同时作为 IBellTimeline 与其他模块的 IHostedService。
        services.AddSingleton<BellTimelineService>();
        services.AddSingleton<IBellTimeline>(sp => sp.GetRequiredService<BellTimelineService>());
        services.AddSingleton<IBellStateController>(sp => sp.GetRequiredService<BellTimelineService>());
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<BellTimelineService>());

        // Harmony 覆盖在 BellTimelineService 之后启动，确保能读到虚拟状态。
        services.AddSingleton<HarmonyPatcher>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<HarmonyPatcher>());

        // Windows 防休眠：只在 EnableBell && KeepAwake 时真正启动后台线程。
        services.AddSingleton<KeepAwakeService>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<KeepAwakeService>());

        // 让「档案编辑 → 时间点 → 附加设置」里直接出现预备铃提前量输入框。
        // 不注册的话只能往档案里写数据，用户在课表里看不到也改不了。
        services.AddAttachedSettingsControl<BellSlotSettingsControl>();

        // AddNotificationProvider<T> 只登记为 IHostedService，不注册 T 本身。
        services.AddNotificationProvider<BellNotificationProvider>();

        // 设置入口统一由 Plugin 注册到 ClassExlandSettingsPage 的“预备铃”标签。
        return services;
    }
}
