using ClassExland.Features.Lucky;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

public sealed class LuckySettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cx-lucky-settings-" + Guid.NewGuid().ToString("N"));

    public LuckySettingsTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void 设置页覆盖的全部字段能够保存并重新读取()
    {
        var store = new LuckyConfigStore(new PluginPaths(_root));
        var expected = new LuckyConfig
        {
            Enabled = true,
            HistoryPath = Path.Combine(_root, "custom-history.json"),
            PollIntervalSeconds = 7,
            MaskDurationSeconds = 9,
            OverlayDurationSeconds = 21,
            OverlayTemplate = "恭喜 {names}",
            EnableMask = true,
            MaskLeftIcon = "\uE111",
            MaskRightIcon = "\uE222",
            EnableSpeech = true,
            SkipExistingOnStart = false
        };

        Assert.True(store.Save(expected));
        var actual = store.Load();

        Assert.True(actual.Enabled);
        Assert.Equal(expected.HistoryPath, actual.HistoryPath);
        Assert.Equal(7, actual.PollIntervalSeconds);
        Assert.Equal(9, actual.MaskDurationSeconds);
        Assert.Equal(21, actual.OverlayDurationSeconds);
        Assert.Equal("恭喜 {names}", actual.OverlayTemplate);
        Assert.True(actual.EnableMask);
        Assert.Equal("\uE111", actual.MaskLeftIcon);
        Assert.Equal("\uE222", actual.MaskRightIcon);
        Assert.True(actual.EnableSpeech);
        Assert.False(actual.SkipExistingOnStart);
    }

    [Fact]
    public void 首次打开设置生成安全默认配置且保持关闭()
    {
        var store = new LuckyConfigStore(new PluginPaths(_root));

        var config = store.Load();

        Assert.True(File.Exists(store.ConfigPath));
        Assert.False(config.Enabled);
        Assert.Equal("", config.HistoryPath);
        Assert.Equal(3, config.MaskDurationSeconds);
        Assert.Equal(5, config.OverlayDurationSeconds);
        Assert.Equal("抽到了：{names}", config.OverlayTemplate);
    }

    [Fact]
    public void 非法数值与空文案在保存时收敛()
    {
        var store = new LuckyConfigStore(new PluginPaths(_root));
        Assert.True(store.Save(new LuckyConfig
        {
            PollIntervalSeconds = 0,
            MaskDurationSeconds = 999,
            OverlayDurationSeconds = -1,
            OverlayTemplate = " ",
            MaskLeftIcon = null!,
            MaskRightIcon = null!
        }));

        var config = store.Load();

        Assert.Equal(2, config.PollIntervalSeconds);
        Assert.Equal(3, config.MaskDurationSeconds);
        Assert.Equal(5, config.OverlayDurationSeconds);
        Assert.Equal("抽到了：{names}", config.OverlayTemplate);
        Assert.Equal("\uE823", config.MaskLeftIcon);
        Assert.Equal("", config.MaskRightIcon);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(31, 3)]
    [InlineData(3, 3)]
    public void 遮罩时长收敛到一秒以上三十秒以内(int raw, int expected)
    {
        var cfg = LuckyConfig.Sanitize(new LuckyConfig { MaskDurationSeconds = raw });

        Assert.Equal(expected, cfg.MaskDurationSeconds);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(61, 5)]
    [InlineData(5, 5)]
    public void 正文时长收敛到一秒以上六十秒以内(int raw, int expected)
    {
        var cfg = LuckyConfig.Sanitize(new LuckyConfig { OverlayDurationSeconds = raw });

        Assert.Equal(expected, cfg.OverlayDurationSeconds);
    }

    [Fact]
    public void 文档字段与实际模型一致_不保留失效模板字段()
    {
        var propertyNames = typeof(LuckyConfig).GetProperties().Select(property => property.Name).ToHashSet();

        Assert.Contains("OverlayTemplate", propertyNames);
        Assert.Contains("EnableMask", propertyNames);
        Assert.Contains("MaskLeftIcon", propertyNames);
        Assert.Contains("MaskRightIcon", propertyNames);
        Assert.DoesNotContain("MessageTemplate", propertyNames);
        Assert.DoesNotContain("MaskTitle", propertyNames);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
