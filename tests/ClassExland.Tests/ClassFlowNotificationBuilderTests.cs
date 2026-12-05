using ClassExland.Contracts;
using ClassExland.Features.ClassFlow;
using ClassIsland.Core.Models.Notification.Templates;
using Xunit;

namespace ClassExland.Tests;

public sealed class ClassFlowNotificationBuilderTests
{
    [Fact]
    public void Plan_连堂使用连堂文案与遮罩字()
    {
        var settings = new ClassFlowSettings
        {
            ConsecutiveText = "  继续上课，请保持安静  ",
            ConsecutiveMaskText = "  继续上课  ",
            TutoringText = "做题时间结束，开始讲课",
            TutoringMaskText = "开始讲课"
        };

        var notice = ClassFlowNotificationBuilder.Plan(settings, BellMomentKind.ConsecutiveContinue);

        Assert.NotNull(notice);
        Assert.Equal("继续上课，请保持安静", notice.Text);
        Assert.Equal("继续上课", notice.MaskText);
        Assert.Equal(TimeSpan.FromSeconds(3), notice.MaskDuration);
        Assert.Equal(TimeSpan.FromSeconds(8), notice.NoticeDuration);
        Assert.True(notice.HasMask);
    }

    [Fact]
    public void Plan_晚辅导使用晚辅导文案与遮罩字()
    {
        var settings = new ClassFlowSettings
        {
            ConsecutiveText = "继续上课，请保持安静",
            ConsecutiveMaskText = "继续上课",
            TutoringText = "  做题时间结束，开始讲课  ",
            TutoringMaskText = "  开始讲课  "
        };

        var notice = ClassFlowNotificationBuilder.Plan(settings, BellMomentKind.TutoringSplit);

        Assert.NotNull(notice);
        Assert.Equal("做题时间结束，开始讲课", notice.Text);
        Assert.Equal("开始讲课", notice.MaskText);
        Assert.True(notice.HasMask);
    }

    [Theory]
    [InlineData(BellMomentKind.PreClassNotice)]
    [InlineData(BellMomentKind.PrepareBell)]
    [InlineData(BellMomentKind.ClassOnNotice)]
    [InlineData(BellMomentKind.ClassEnd)]
    [InlineData(BellMomentKind.ActivityAdvanceNotice)]
    [InlineData(BellMomentKind.ClassPrepare)]
    public void Plan_其他时刻不生成提示(BellMomentKind kind)
    {
        Assert.Null(ClassFlowNotificationBuilder.Plan(new ClassFlowSettings(), kind));
    }

    [Fact]
    public void Plan_横幅文案为空时不生成提示()
    {
        var settings = new ClassFlowSettings { ConsecutiveText = "   " };

        Assert.Null(ClassFlowNotificationBuilder.Plan(settings, BellMomentKind.ConsecutiveContinue));
    }

    [Theory]
    [InlineData(0, "继续上课")]
    [InlineData(3, "   ")]
    public void Plan_遮罩秒数为零或遮罩字为空时只保留横幅(int maskSeconds, string maskText)
    {
        var settings = new ClassFlowSettings
        {
            MaskSeconds = maskSeconds,
            ConsecutiveMaskText = maskText
        };

        var notice = ClassFlowNotificationBuilder.Plan(settings, BellMomentKind.ConsecutiveContinue);

        Assert.NotNull(notice);
        Assert.False(notice.HasMask);
        Assert.Equal(TimeSpan.Zero, notice.MaskDuration);
        Assert.Equal("", notice.MaskText);
    }

    [Fact]
    public void Plan_时长按安全范围夹取()
    {
        var settings = new ClassFlowSettings
        {
            NoticeSeconds = 1,
            MaskSeconds = 999
        };

        var notice = ClassFlowNotificationBuilder.Plan(settings, BellMomentKind.ConsecutiveContinue);

        Assert.NotNull(notice);
        Assert.Equal(TimeSpan.FromSeconds(3), notice.NoticeDuration);
        Assert.Equal(TimeSpan.FromSeconds(30), notice.MaskDuration);

        settings.NoticeSeconds = 999;
        settings.MaskSeconds = -5;
        notice = ClassFlowNotificationBuilder.Plan(settings, BellMomentKind.ConsecutiveContinue);

        Assert.NotNull(notice);
        Assert.Equal(TimeSpan.FromSeconds(60), notice.NoticeDuration);
        Assert.False(notice.HasMask);
    }

    [Fact]
    public void Build_晚辅导返回双图标遮罩与居中横幅()
    {
        var request = ClassFlowNotificationBuilder.Build(new ClassFlowSettings(), BellMomentKind.TutoringSplit);

        Assert.NotNull(request);
        Assert.Equal(TwoIconsMaskTemplateData.TemplateResourceKey, request.MaskContent.ContentTemplateResourceKey);
        Assert.Equal(SimpleTextTemplateData.TemplateResourceKey, request.OverlayContent!.ContentTemplateResourceKey);
        Assert.Equal(TimeSpan.FromSeconds(3), request.MaskContent.Duration);
        Assert.Equal(TimeSpan.FromSeconds(8), request.OverlayContent.Duration);
    }

    [Fact]
    public void Build_关闭遮罩后横幅仍带居中模板键()
    {
        var settings = new ClassFlowSettings { MaskSeconds = 0 };

        var request = ClassFlowNotificationBuilder.Build(settings, BellMomentKind.ConsecutiveContinue);

        Assert.NotNull(request);
        Assert.Equal(SimpleTextTemplateData.TemplateResourceKey, request.OverlayContent!.ContentTemplateResourceKey);
        Assert.True(request.MaskContent.Duration <= TimeSpan.FromMilliseconds(500));
    }
}
