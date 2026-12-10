using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using ClassExland.Contracts;
using ClassExland.Features.Bell;
using ClassExland.Features.Bridge;
using ClassExland.Features.ClassFlow;
using ClassExland.Features.Duty;
using ClassExland.Features.Duty.Services;
using ClassExland.Features.Duty.Views.SettingsPages;
using ClassExland.Features.Layout;
using ClassExland.Features.Lucky;
using ClassExland.Features.Remote;
using ClassExland.Features.Update;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ClassExland;

[PluginEntrance]
public class Plugin : PluginBase
{
    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        var paths = new PluginPaths(PluginConfigFolder);
        services.AddSingleton<IPluginPaths>(paths);

        // 配置持久化保障：必须在任何配置类被解析之前跑，
        // 这样即使上一轮运行把某个 json 写坏了（空文件/非法 JSON），
        // 也是先从快照补回来，再让各模块去读——而不是让模块拿默认值覆盖用户配置。
        var guard = new ConfigSnapshotGuard(paths);
        guard.EnsureHealthy();
        services.AddSingleton(guard);

        var dutySettings = DutyService.Load(paths);
        services.AddSingleton(dutySettings);

        services.AddSingleton<HostConfigWriteGuard>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<HostConfigWriteGuard>());

        // 连堂/晚辅导要在 Bell 之前注册：铃声时间线构建时会读这份配置。
        services.AddClassFlow();
        services.AddBell();
        services.AddDuty();
        services.AddLayout();
        services.AddRemoteSync();
        services.AddPluginUpdate();
        services.AddLucky();
        services.AddCommandBridge();

        services.AddTransient<BellSettingsPage>();
        services.AddTransient<DutySettingsPage>();
        services.AddTransient<LayoutSettingsPage>();
        services.AddTransient<LuckySettingsPage>();
        services.AddTransient<RemoteSettingsPage>();

        // 每个模块各自一个设置入口：导航栏里是可折叠的多个条目，
        // 不再用一个页面塞 TabControl（那样会嵌套滚动、标题重复，也不好找）。
        services.AddSettingsPage<BellSettingsPage>();
        services.AddSettingsPage<DutySettingsPage>();
        services.AddSettingsPage<LayoutSettingsPage>();
        services.AddSettingsPage<LuckySettingsPage>();
        services.AddSettingsPage<RemoteSettingsPage>();
        services.AddSettingsPage<ClassFlowSettingsPage>();
    }
}
