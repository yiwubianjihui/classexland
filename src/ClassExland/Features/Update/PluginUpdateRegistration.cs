using ClassExland.Contracts;
using ClassExland.Features.Remote;
using ClassExland.Features.Update;
using ClassExland.Infra;
using ClassExland.Updater;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Update;

public static class PluginUpdateRegistration
{
    public static IServiceCollection AddPluginUpdate(this IServiceCollection services)
    {
        services.TryAddSingleton<IPluginUpdateClock, SystemPluginUpdateClock>();
        services.TryAddSingleton<IPluginUpdateEnvironment>(sp => new HostPluginUpdateEnvironment(
            sp, sp.GetRequiredService<IPluginPaths>(), clock: sp.GetRequiredService<IPluginUpdateClock>()));
        services.TryAddSingleton<IPluginUpdateProcessLauncher, PluginUpdateProcessLauncher>();
        services.TryAddSingleton(sp => new UpdateOptionsStore(
            sp.GetRequiredService<IPluginPaths>().Get(UpdateOptionsStore.FileName)));
        services.TryAddSingleton<IPluginUpdateService>(sp => new PluginUpdateService(
            sp.GetRequiredService<RemoteConfigStore>(), sp.GetRequiredService<IPluginPaths>(),
            sp.GetRequiredService<IPluginUpdateEnvironment>(), sp.GetRequiredService<IPluginUpdateClock>(),
            new RemoteUpdateHttpAdapter(() => sp.GetRequiredService<RemoteConfigStore>().Load()),
            sp.GetRequiredService<IPluginUpdateProcessLauncher>(),
            sp.GetService<RemoteNotificationService>() is { } remote ? new PluginUpdateNotifications(remote) : new PluginUpdateNotifications(),
            sp.GetRequiredService<UpdateOptionsStore>()));
        services.AddSingleton<IHostedService>(sp => (PluginUpdateService)sp.GetRequiredService<IPluginUpdateService>());
        return services;
    }
}
