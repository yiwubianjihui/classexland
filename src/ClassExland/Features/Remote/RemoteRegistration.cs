using ClassExland.Features.Layout;
using ClassIsland.Core.Extensions.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Remote;

public static class RemoteRegistration
{
    /// <summary>注册远程配置同步与多档案切换。Web 管理页由 Bridge 模块提供，不在此重复注册。</summary>
    public static IServiceCollection AddRemoteSync(this IServiceCollection services)
    {
        // 注意：ICommandDispatcher 由 Bridge（AddCommandBridge）注册。本模块不注册它的任何
        // 实现，改用 IServiceProvider 惰性解析，缺失时安全降级，避免注册顺序冲突。
        services.AddSingleton<RemoteConfigStore>();
        services.AddSingleton<RemoteStateStore>();
        services.AddSingleton<RemoteAuditLogger>();
        services.AddSingleton<SafeConfigWriter>();
        services.AddSingleton<RemoteMergeBaseStore>();
        services.AddSingleton<CorePaths>();
        services.AddSingleton<CoreConfigWriter>();

        // LayoutModule 已在 AddLayout 注册；仅导出窄热重载接口，避免修改其注册文件或形成循环依赖。
        services.TryAddSingleton<ILayoutReloadService>(sp => sp.GetRequiredService<LayoutModule>());

        // Bridge 按接口全名反射探测，必须注册为 DI 服务。
        services.AddSingleton<IProfileService, ProfileSwitchService>();

        // 同一实例既作为 HostedService 运行，也作为 IRemoteSyncService 供 Bridge 反射调用。
        services.AddSingleton<RemoteSyncModule>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<RemoteSyncModule>());
        services.AddSingleton<IRemoteSyncService>(sp => sp.GetRequiredService<RemoteSyncModule>());

        // 远程设置只展示脱敏状态与操作入口，由统一 Class-Exland 设置页承载。
        // 地址、令牌、HMAC 等服务器配置只能编辑 remote.json，不在设置页暴露。
        services.AddSingleton(sp => new RemoteNotificationService(
            sp.GetRequiredService<RemoteStateStore>(),
            sp.GetRequiredService<RemoteConfigStore>(),
            sp.GetRequiredService<Contracts.IPluginPaths>(),
            sp.GetRequiredService<RemoteAuditLogger>(),
            () => sp.GetRequiredService<Bridge.BridgeEndpoint>().Ensure().WebUrl ?? "",
            // 上课期间不弹 Toast：远程状态由课表最右侧的 RemoteStatusComponent 常驻展示。
            toastAllowed: () => false));

        return services;
    }
}
