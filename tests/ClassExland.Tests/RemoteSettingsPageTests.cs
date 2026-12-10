using ClassExland.Features.Remote;
using Xunit;

namespace ClassExland.Tests;

public sealed class RemoteSettingsPageTests
{
    [Fact]
    public void 状态与异常不会显示服务器地址或令牌()
    {
        var config = new RemoteConfig
        {
            ServerUrl = "https://class.example.test",
            ActiveServerUrl = "https://192.0.2.10",
            BackupServerUrls = new() { "https://backup.example.test" },
            BearerToken = "top-secret-token",
            HmacSecret = "hmac-secret"
        };
        var text = "failed https://class.example.test/config token=abc top-secret-token 192.0.2.10";

        var redacted = RemoteSettingsRedaction.Sanitize(text, config);

        Assert.DoesNotContain("class.example.test", redacted);
        Assert.DoesNotContain("192.0.2.10", redacted);
        Assert.DoesNotContain("backup.example.test", redacted);
        Assert.DoesNotContain("top-secret-token", redacted);
        Assert.DoesNotContain("token=abc", redacted);
        Assert.Contains("[服务器地址已隐藏]", redacted);
    }

    [Fact]
    public void 版本差异中的敏感JSON字段和URL会被隐藏()
    {
        var text = "{\"BearerToken\":\"secret-value\",\"ServerUrl\":\"https://host.example.test\"}";

        var redacted = RemoteSettingsRedaction.Sanitize(text, new RemoteConfig());

        Assert.DoesNotContain("secret-value", redacted);
        Assert.DoesNotContain("host.example.test", redacted);
        Assert.Contains("敏感配置已隐藏", redacted);
        Assert.Contains("服务器地址已隐藏", redacted);
    }
}
