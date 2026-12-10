using System.Text.Json;
using ClassExland.Features.Bridge;
using Xunit;

namespace ClassExland.Tests;

public class LoopbackWebViewTests
{
    [Fact]
    public void 命令目录_唯一且默认参数都是JSON对象()
    {
        var names = LoopbackCommandCatalog.Definitions.Select(x => x.Name).ToArray();

        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, name => Assert.True(LoopbackCommandCatalog.IsAllowed(name)));
        Assert.All(LoopbackCommandCatalog.Definitions, definition =>
        {
            using var doc = JsonDocument.Parse(definition.DefaultArgsJson);
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        });
    }

    [Fact]
    public void Web白名单_排除任意shell迁移与任意文件读写()
    {
        foreach (var command in new[] { "shell", "sh", "powershell", "migrate", "backup.restore", "bell.import", "bell.export", "duty.import", "audit.export" })
            Assert.False(LoopbackCommandCatalog.IsAllowed(command));

        Assert.True(LoopbackCommandCatalog.IsAllowed(CommandNames.Config.Set));
        Assert.True(LoopbackCommandCatalog.IsAllowed(CommandNames.Config.Rollback));
        Assert.True(LoopbackCommandCatalog.IsAllowed(CommandNames.Remote.Upload));
    }

    [Fact]
    public void 高危节点_默认要求二次确认()
    {
        foreach (var command in new[]
        {
            CommandNames.Config.Set, CommandNames.Config.Rollback,
            CommandNames.Remote.Upload, CommandNames.Remote.Rollback,
            CommandNames.Profile.Switch, CommandNames.ClassState.Set,
            CommandNames.Plugin.Update, CommandNames.Web.Stop
        })
        {
            var definition = LoopbackCommandCatalog.Find(command);
            Assert.NotNull(definition);
            Assert.True(definition!.Dangerous);
            Assert.True(CommandNames.IsWrite(command));
        }
    }

    [Fact]
    public void 视图_包含版本同步上传与手动命令节点且不嵌入令牌()
    {
        var html = LoopbackWebPage.Build();

        Assert.Contains("id=\"versionCard\"", html);
        Assert.Contains("id=\"versionRows\"", html);
        Assert.Contains("id=\"argsEditor\"", html);
        Assert.Contains("id=\"dangerConfirm\"", html);
        Assert.Contains("/api/upload", html);
        Assert.Contains("config.rollback", html);
        Assert.Contains("remote.rollback", html);
        Assert.Contains("id=\"pluginUpdateCard\"", html);
        Assert.Contains("id=\"pluginCurrentVersion\"", html);
        Assert.Contains("id=\"pluginLatestVersion\"", html);
        Assert.Contains("id=\"pluginUpdateStage\"", html);
        Assert.Contains("id=\"pluginUpdateError\"", html);
        Assert.Contains("checkPluginUpdate()", html);
        Assert.Contains("stagePluginUpdate()", html);
        Assert.Contains("applyPluginUpdate()", html);
        Assert.Contains("plugin.update", html);
        Assert.Contains("restart: 'auto', confirm: 'yes'", html);
        Assert.Contains("restart: 'now', confirm: 'yes'", html);
        Assert.Contains("headers.Authorization = 'Bearer ' + token", html, StringComparison.Ordinal);
        Assert.DoesNotContain("TODO", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void 脱敏_覆盖嵌套密钥URL令牌与错误消息()
    {
        var value = new
        {
            Token = "bridge-secret",
            HmacSecret = "hmac-secret",
            Nested = new { BearerToken = "bearer-secret", Note = "failed token=query-secret; Authorization=header-secret", Raw = "raw-bridge-secret" },
            Url = "https://example.com/?token=url-secret",
            Message = "Bearer abc.def.ghi"
        };

        var json = BridgeRedaction.Sanitize(value, "raw-bridge-secret");
        var text = json.GetRawText();

        Assert.DoesNotContain("bridge-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hmac-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("bearer-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("query-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("header-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("url-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("abc.def.ghi", text, StringComparison.Ordinal);
        Assert.DoesNotContain("raw-bridge-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", text, StringComparison.Ordinal);
        Assert.Contains("***", text, StringComparison.Ordinal);
        var address = BridgeRedaction.SanitizeText("failed https://station.example 192.0.2.10");
        Assert.DoesNotContain("station.example", address, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.10", address, StringComparison.Ordinal);
        var embedded = BridgeRedaction.SanitizeText("""{"HmacSecret":"embedded-hmac","safe":1}""");
        Assert.DoesNotContain("embedded-hmac", embedded, StringComparison.Ordinal);
        Assert.Contains("***", embedded, StringComparison.Ordinal);
    }
}
