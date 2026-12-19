using System.Text.Json;
using ClassExland.Features.Remote;
using Xunit;

namespace ClassExland.Tests;

public sealed class CoreConfigSanitizeTests
{
    [Fact]
    public void 上传投影只保留白名单键并去除真实宿主敏感键()
    {
        const string local = """
        {
          "Scale": 0.75,
          "CurrentComponentConfig": "dinnerbreak",
          "Opacity": 0.5,
          "IsClassPrepareNotificationEnabled": true,
          "DebugGithubAuthKey": "secret-token",
          "UpdateArtifactHash": "abc123",
          "SelectedUpdateMirrorV3": "https://mirror.invalid",
          "IsDebugEnabled": true,
          "SomethingCredential": "pw"
        }
        """;

        var upload = CoreConfigPolicy.SanitizeSettingsForUpload(local);
        using var doc = JsonDocument.Parse(upload);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToArray();
        Assert.Equal(new[]
        {
            "CurrentComponentConfig", "IsClassPrepareNotificationEnabled", "Opacity", "Scale"
        }, keys);
        Assert.Equal(0.75, doc.RootElement.GetProperty("Scale").GetDouble());
        Assert.DoesNotContain("secret-token", upload);
        Assert.DoesNotContain("abc123", upload);
        Assert.True(CoreConfigPolicy.ValidateOutgoingCore(upload, Array.Empty<string>()).Ok);
    }

    [Fact]
    public void 上传投影对非法JSON与原样敏感键保持安全()
    {
        Assert.Equal("{}", CoreConfigPolicy.SanitizeSettingsForUpload("not json"));
        Assert.Equal("{}", CoreConfigPolicy.SanitizeSettingsForUpload("[]"));
        // 未清洗的原文件仍会被 ValidateOutgoingCore 拒绝（保留原有安全兜底）
        Assert.False(CoreConfigPolicy.ValidateOutgoingCore("{\"UpdateArtifactHash\":\"x\"}", Array.Empty<string>()).Ok);
    }
}
