using ClassExland.Features.Lucky;
using ClassIsland.Core.Models.Notification.Templates;
using Xunit;

namespace ClassExland.Tests;

public sealed class LuckyBroadcastTests
{
    [Fact]
    public void 遮罩文案是抽中的人名_横幅才套模板()
    {
        var notice = LuckyNotificationBuilder.Plan(LuckyConfig.Sanitize(null), "连抽：张三、李四、王五");

        Assert.Equal("张三、李四、王五", notice.MaskText);
        Assert.Equal("抽到了：张三、李四、王五", notice.OverlayText);
    }

    [Fact]
    public void 单人抽选遮罩与横幅都只显示该人名()
    {
        var notice = LuckyNotificationBuilder.Plan(LuckyConfig.Sanitize(null), "张三");

        Assert.Equal("张三", notice.MaskText);
        Assert.Equal("抽到了：张三", notice.OverlayText);
    }

    [Fact]
    public void 自定义正文模板只影响横幅不影响遮罩人名()
    {
        var cfg = LuckyConfig.Sanitize(new LuckyConfig { OverlayTemplate = "恭喜 {names} 被抽中！" });

        var notice = LuckyNotificationBuilder.Plan(cfg, "张三");

        Assert.Equal("张三", notice.MaskText);
        Assert.Equal("恭喜 张三 被抽中！", notice.OverlayText);
    }

    [Fact]
    public void 默认时长为遮罩三秒横幅五秒()
    {
        var notice = LuckyNotificationBuilder.Plan(LuckyConfig.Sanitize(null), "张三");

        Assert.Equal(TimeSpan.FromSeconds(3), notice.MaskDuration);
        Assert.Equal(TimeSpan.FromSeconds(5), notice.OverlayDuration);
        Assert.True(notice.MaskDuration >= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void 关闭时机是遮罩加横幅再加宽限_不只算横幅()
    {
        var cfg = LuckyConfig.Sanitize(new LuckyConfig
        {
            MaskDurationSeconds = 3,
            OverlayDurationSeconds = 5
        });

        var notice = LuckyNotificationBuilder.Plan(cfg, "张三");

        Assert.Equal(TimeSpan.FromSeconds(3 + 5 + 2), notice.CloseAfter);
        Assert.Equal(notice.MaskDuration + notice.OverlayDuration + LuckyNotice.CloseGrace,
            notice.CloseAfter);
    }

    [Fact]
    public void 构建的请求使用宿主蓝色双图标遮罩与居中横幅()
    {
        var notice = LuckyNotificationBuilder.Plan(LuckyConfig.Sanitize(null), "张三");

        var request = LuckyNotificationBuilder.Build(notice);

        // 蓝色底来自宿主遮罩容器（FluentTheme 的 AccentFillColorDefaultBrush），
        // 这里只走宿主模板，不裸用 new NotificationContent。
        Assert.Equal(TwoIconsMaskTemplateData.TemplateResourceKey, request.MaskContent.ContentTemplateResourceKey);
        var mask = Assert.IsType<TwoIconsMaskTemplateData>(request.MaskContent.Content);
        Assert.Equal("张三", mask.Text);
        Assert.Equal(TimeSpan.FromSeconds(3), request.MaskContent.Duration);

        Assert.Equal(SimpleTextTemplateData.TemplateResourceKey, request.OverlayContent!.ContentTemplateResourceKey);
        var overlay = Assert.IsType<SimpleTextTemplateData>(request.OverlayContent.Content);
        Assert.Equal("抽到了：张三", overlay.Text);
        Assert.Equal(TimeSpan.FromSeconds(5), request.OverlayContent.Duration);
    }

    [Fact]
    public void 语音开关关闭时不朗读()
    {
        var cfg = LuckyConfig.Sanitize(new LuckyConfig { EnableSpeech = false });
        var notice = LuckyNotificationBuilder.Plan(cfg, "张三");

        Assert.Null(notice.SpeechText);
        var request = LuckyNotificationBuilder.Build(notice);
        Assert.False(request.RequestNotificationSettings.IsSpeechEnabled);
        Assert.False(request.OverlayContent!.IsSpeechEnabled);
        Assert.Equal("", request.OverlayContent.SpeechContent);
    }

    [Fact]
    public void 语音开关打开时朗读横幅全文()
    {
        var cfg = LuckyConfig.Sanitize(new LuckyConfig { EnableSpeech = true });
        var notice = LuckyNotificationBuilder.Plan(cfg, "张三");

        Assert.Equal("抽到了：张三", notice.SpeechText);
        var request = LuckyNotificationBuilder.Build(notice);
        Assert.True(request.RequestNotificationSettings.IsSpeechEnabled);
        Assert.True(request.OverlayContent!.IsSpeechEnabled);
        Assert.Equal("抽到了：张三", request.OverlayContent.SpeechContent);
    }
}
