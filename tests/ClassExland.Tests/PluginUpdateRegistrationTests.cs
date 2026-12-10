using ClassExland.Features.Update;
using ClassExland.Infra;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ClassExland.Tests;

public class PluginUpdateRegistrationTests
{
    [Fact]
    public void DI_注册公开契约和宿主服务且可读取状态()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClassExlandTests", Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            services.AddSingleton<ClassExland.Contracts.IPluginPaths>(new PluginPaths(root));
            services.AddSingleton<ClassExland.Features.Remote.RemoteConfigStore>();
            services.AddPluginUpdate();
            using var provider = services.BuildServiceProvider();
            var update = provider.GetRequiredService<IPluginUpdateService>();
            Assert.IsType<PluginUpdateService>(update);
            Assert.Equal(PluginUpdateStage.Idle, update.Status.Stage);
            Assert.Contains(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), service => service is PluginUpdateService);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
