using ClassExland.Features.Notifications;
using ClassIsland.Core.Models.Notification;
using ClassIsland.Core.Models.Notification.Templates;
using Xunit;

namespace ClassExland.Tests;

public sealed class NotificationRequestFactoryTests
{
    [Fact]
    public void Banner_使用居中文本模板与极短空遮罩()
    {
        var duration = TimeSpan.FromSeconds(8);

        var request = NotificationRequestFactory.Banner("继续上课，请保持安静", duration);

        Assert.Equal(SimpleTextTemplateData.TemplateResourceKey, request.OverlayContent!.ContentTemplateResourceKey);
        var overlay = Assert.IsType<SimpleTextTemplateData>(request.OverlayContent.Content);
        Assert.Equal("继续上课，请保持安静", overlay.Text);
        Assert.Equal(duration, request.OverlayContent.Duration);
        Assert.True(request.MaskContent.Duration > TimeSpan.Zero);
        Assert.True(request.MaskContent.Duration < TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public void MaskedBanner_使用双图标遮罩与居中横幅()
    {
        var maskDuration = TimeSpan.FromSeconds(3);
        var overlayDuration = TimeSpan.FromSeconds(8);

        var request = NotificationRequestFactory.MaskedBanner(
            "开始讲课", "做题时间结束，开始讲课", maskDuration, overlayDuration);

        Assert.Equal(TwoIconsMaskTemplateData.TemplateResourceKey, request.MaskContent.ContentTemplateResourceKey);
        var mask = Assert.IsType<TwoIconsMaskTemplateData>(request.MaskContent.Content);
        Assert.Equal("开始讲课", mask.Text);
        Assert.Equal(maskDuration, request.MaskContent.Duration);
        Assert.Equal(SimpleTextTemplateData.TemplateResourceKey, request.OverlayContent!.ContentTemplateResourceKey);
        var overlay = Assert.IsType<SimpleTextTemplateData>(request.OverlayContent.Content);
        Assert.Equal("做题时间结束，开始讲课", overlay.Text);
        Assert.Equal(overlayDuration, request.OverlayContent.Duration);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 每条请求都关闭宿主音效涟漪与置顶(bool masked)
    {
        var request = CreateRequest(masked, null);
        var settings = request.RequestNotificationSettings;

        Assert.True(settings.IsSettingsEnabled);
        Assert.True(settings.IsNotificationEnabled);
        Assert.False(settings.IsNotificationSoundEnabled);
        Assert.False(settings.IsNotificationEffectEnabled);
        Assert.False(settings.IsNotificationTopmostEnabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 未提供语音文本时内容与设置都不朗读(bool masked)
    {
        var request = CreateRequest(masked, null);

        Assert.False(request.RequestNotificationSettings.IsSpeechEnabled);
        Assert.False(request.OverlayContent!.IsSpeechEnabled);
        Assert.Equal("", request.OverlayContent.SpeechContent);
        if (masked)
        {
            Assert.False(request.MaskContent.IsSpeechEnabled);
            Assert.Equal("", request.MaskContent.SpeechContent);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 提供语音文本时内容与设置都朗读该文本(bool masked)
    {
        const string speech = "开始讲课";
        var request = CreateRequest(masked, speech);

        Assert.True(request.RequestNotificationSettings.IsSpeechEnabled);
        Assert.True(request.OverlayContent!.IsSpeechEnabled);
        Assert.Equal(speech, request.OverlayContent.SpeechContent);
        if (masked)
        {
            Assert.True(request.MaskContent.IsSpeechEnabled);
            Assert.Equal(speech, request.MaskContent.SpeechContent);
        }
    }

    private static NotificationRequest CreateRequest(bool masked, string? speechText)
        => masked
            ? NotificationRequestFactory.MaskedBanner("开始讲课", "做题时间结束，开始讲课",
                TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8), speechText)
            : NotificationRequestFactory.Banner("做题时间结束，开始讲课", TimeSpan.FromSeconds(8), speechText);
}
