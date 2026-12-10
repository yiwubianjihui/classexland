using System.Text.Json;
using ClassExland.Features.Bell;
using ClassExland.Features.Layout.Controls;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 两个「已停用」字段的永久兼容性回归（Task F 的守门用例）。
/// 字段保留但不再生效，前提是旧配置文件还能读、还能原样写回；将来有人删字段，
/// 这两个用例会直接编译失败/断言失败，而不是让某台教室机的配置静默丢掉一项。
/// </summary>
public class DeprecatedSettingCompatTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "cx-deprecated-" + Guid.NewGuid().ToString("N"));

    public DeprecatedSettingCompatTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录留给系统回收 */ }
    }

    private PluginPaths Paths => new(_root);

    private string OptionsPath => Paths.Get("bell-options.json");

    [Fact]
    public void 启动补发窗口_旧值读取与保存往返保持()
    {
        // 落盘就是 PascalCase（BellSettings 没有开 PropertyNameCaseInsensitive）。
        File.WriteAllText(OptionsPath,
            "{\"EnableBell\":true,\"MakeupWindowSeconds\":900,\"KeepAwake\":true}");
        Assert.Equal(900, new BellSettings(Paths).MakeupWindowSeconds);

        var settings = new BellSettings(Paths);
        settings.MakeupWindowSeconds = 1234;
        settings.Save();

        var text = File.ReadAllText(OptionsPath);
        Assert.Contains("MakeupWindowSeconds", text, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(text);
        Assert.Equal(1234, doc.RootElement.GetProperty("MakeupWindowSeconds").GetInt32());
        Assert.Equal(1234, new BellSettings(Paths).MakeupWindowSeconds);
    }

    [Fact]
    public void 启动补发窗口_缺字段与未知字段都不影响读取()
    {
        File.WriteAllText(OptionsPath, "{\"EnableBell\":true}");
        Assert.Equal(1800, new BellSettings(Paths).MakeupWindowSeconds);   // DTO 默认值

        File.WriteAllText(OptionsPath,
            "{\"EnableBell\":true,\"MakeupWindowSeconds\":600,\"FutureField\":{\"a\":1}}");
        Assert.Equal(600, new BellSettings(Paths).MakeupWindowSeconds);
    }

    [Fact]
    public void 放学后显示已放学_按教室实际JSON反序列化并容忍未知成员()
    {
        // 现场形态（两班 ComponentLayouts/*.json 的组件 Settings 节点）：宿主会把 IsActive 写进来。
        const string Json = "{\"Title\":\"剩余\",\"ShowAfterSchool\":true,\"IsActive\":false}";
        var settings = JsonSerializer.Deserialize<CountdownComponentSettings>(Json);

        Assert.NotNull(settings);
        Assert.Equal("剩余", settings!.Title);
        Assert.True(settings.ShowAfterSchool);

        const string Off = "{\"Title\":\"剩余\",\"ShowAfterSchool\":false,\"IsActive\":true}";
        Assert.False(JsonSerializer.Deserialize<CountdownComponentSettings>(Off)!.ShowAfterSchool);

        // 字段仍在类上：删掉字段这个断言就编不过。
        var round = JsonSerializer.Serialize(new CountdownComponentSettings { ShowAfterSchool = false });
        using var doc = JsonDocument.Parse(round);
        Assert.False(doc.RootElement.GetProperty("ShowAfterSchool").GetBoolean());
    }

    [Fact]
    public void 已停用字段不再影响倒计时显示判定()
    {
        // ShowAfterSchool 停用后，策略对放学后时段同样返回 true；否则字段就还活着。
        var evening = new DateTime(2026, 12, 11, 21, 30, 0);
        var morning = new DateTime(2026, 12, 11, 08, 30, 0);
        Assert.True(CountdownComponentPolicy.ShouldShow(evening, isManagementMode: false));
        Assert.True(CountdownComponentPolicy.ShouldShow(morning, isManagementMode: true));
    }
}
