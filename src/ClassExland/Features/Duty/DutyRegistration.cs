using ClassIsland.Core.Extensions.Registry;
using ClassExland.Contracts;
using ClassExland.Features.Activity;
using ClassExland.Features.Duty.Controls;
using ClassExland.Features.Duty.Migration;
using ClassExland.Features.Duty.Models;
using ClassExland.Features.Duty.Popups;
using ClassExland.Features.Duty.Reminders;
using ClassExland.Features.Duty.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Duty;

/// <summary>
/// 值日模块注册入口。Plugin.cs 通过 services.AddDuty() 调用；设置页统一挂载到 Class-Exland。
/// </summary>
public static class DutyRegistration
{
    public static IServiceCollection AddDuty(this IServiceCollection services)
    {
        services.AddSingleton(sp => ActivityService.Load(sp.GetRequiredService<IPluginPaths>()));

        services.AddSingleton<DutyRulesetState>();
        services.AddRule(DutyRulesetState.RuleId, "值日有人", "\uE823",
            _ => DutyRulesetState.Current?.HasPeople == true);

        services.AddSingleton<DutyService>();
        services.AddSingleton<IDutyQuery>(sp => sp.GetRequiredService<DutyService>());
        services.AddSingleton<ActivityService>();
        services.AddSingleton<MigrationService>();
        services.AddSingleton<IDutyMigrationService>(sp => sp.GetRequiredService<MigrationService>());
        services.AddSingleton<IActivityNotifier, ActivityNotifier>();

        // 协调器既是单例服务，也通过同一实例参与宿主生命周期，停止时关闭弹窗并释放钩子。
        services.AddSingleton<DutyPopupCoordinator>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<DutyPopupCoordinator>());

        services.AddComponent<DutyComponent, DutyComponentSettings>();
        services.AddNotificationProvider<DutyReminderProvider>();

        return services;
    }
}
