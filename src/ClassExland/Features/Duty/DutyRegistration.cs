using ClassIsland.Core.Extensions.Registry;
using ClassExland.Contracts;
using ClassExland.Features.Activity;
using ClassExland.Features.Duty.Controls;
using ClassExland.Features.Duty.Migration;
using ClassExland.Features.Duty.Models;
using ClassExland.Features.Duty.Popups;
using ClassExland.Features.Duty.Reminders;
using ClassExland.Features.Duty.Services;
using ClassExland.Features.Duty.Views.SettingsPages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Duty;

/// <summary>
/// 值日模块注册入口。Plugin.cs 通过 services.AddDuty(dutySettings.Enabled) 调用。
/// </summary>
public static class DutyRegistration
{
    public static IServiceCollection AddDuty(this IServiceCollection services, bool registerSettingsPage = true)
    {
        services.AddSingleton(sp => ActivityService.Load(sp.GetRequiredService<IPluginPaths>()));

        services.AddSingleton<DutyService>();
        services.AddSingleton<IDutyQuery>(sp => sp.GetRequiredService<DutyService>());
        services.AddSingleton<ActivityService>();
        services.AddSingleton<MigrationService>();
        services.AddSingleton<IDutyMigrationService>(sp => sp.GetRequiredService<MigrationService>());
        services.AddSingleton<IActivityNotifier, ActivityNotifier>();

        // 协调器既是单例服务，也通过同一实例参与宿主生命周期，停止时关闭弹窗并释放钩子。
        services.AddSingleton<DutyPopupCoordinator>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<DutyPopupCoordinator>());

        if (registerSettingsPage)
        {
            services.AddSettingsPage<DutySettingsPage>();
        }
        services.AddComponent<DutyComponent, DutyComponentSettings>();
        services.AddNotificationProvider<DutyReminderProvider>();

        return services;
    }
}
