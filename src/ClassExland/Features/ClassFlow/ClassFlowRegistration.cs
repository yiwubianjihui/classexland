using ClassExland.Contracts;
using ClassIsland.Core.Extensions.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ClassExland.Features.ClassFlow;

public static class ClassFlowRegistration
{
    public static IServiceCollection AddClassFlow(this IServiceCollection services)
    {
        services.TryAddSingleton(sp => new ClassFlowSettingsStore(
            sp.GetRequiredService<IPluginPaths>().Get(ClassFlowSettingsStore.FileName)));
        services.AddNotificationProvider<ClassFlowNotificationProvider>();
        return services;
    }
}
