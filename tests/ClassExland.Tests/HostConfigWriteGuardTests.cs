using System.Text.Json;
using ClassExland.Infra;
using ClassIsland.Shared.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClassExland.Tests;

[CollectionDefinition("HostConfigWriteGuard", DisableParallelization = true)]
public sealed class HostConfigWriteGuardCollection;

[Collection("HostConfigWriteGuard")]
public sealed class HostConfigWriteGuardTests
{
    [Fact]
    public async Task StartAsync_实际接管宿主配置写入且并发保存不冲突()
    {
        var root = Path.Combine(Path.GetTempPath(), "classexland-host-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "Settings.json");
        var guard = new HostConfigWriteGuard(NullLogger<HostConfigWriteGuard>.Instance);

        await guard.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(HostConfigWriteGuard.IsPatched);

            Parallel.For(0, 40, i => ConfigureFileHelper.SaveConfig(path, new { Value = i }));

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            Assert.InRange(document.RootElement.GetProperty("Value").GetInt32(), 0, 39);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            await guard.StopAsync(CancellationToken.None);
            Directory.Delete(root, recursive: true);
        }
    }
}
