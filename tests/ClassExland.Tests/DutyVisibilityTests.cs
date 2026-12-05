using ClassExland.Features.Duty.Models;
using Xunit;

namespace ClassExland.Tests;

public class DutyVisibilityTests
{
    [Fact]
    public void 无人时隐藏值日组件()
        => Assert.False(DutyFeaturePolicy.ShouldRenderComponent(hasContent: false, isManagementMode: false));

    [Fact]
    public void 有人时显示值日组件()
        => Assert.True(DutyFeaturePolicy.ShouldRenderComponent(hasContent: true, isManagementMode: false));

    [Fact]
    public void 编辑模式即使无人也保留占位()
        => Assert.True(DutyFeaturePolicy.ShouldRenderComponent(hasContent: false, isManagementMode: true));
}
