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
using ClassExland.Views.SettingsPages;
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

        // SDK 2.x 不支持插件自定义设置分组；仅注册一个 Class-Exland 入口，
        // 其余模块页面作为标签内容复用，不单独出现在导航栏。
        services.AddSettingsPage<ClassExlandSettingsPage>();
    }
}
