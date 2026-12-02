using ClassExland.Features.Layout;
using Xunit;

namespace ClassExland.Tests;

public class LayoutStateMatcherTests
{
    private static LayoutApplyRequest Expected() => new("class", "Default", 0.75, 0.5);

    [Fact]
    public void Matches_完全一致为true()
        => Assert.True(LayoutStateMatcher.Matches(new LayoutSnapshot("Default", 0.75, 0.5), Expected()));

    [Theory]
    [InlineData("default")]
    [InlineData("DEFAULT")]
    [InlineData("Offclass")]
    [InlineData("")]
    public void Matches_组件名不一致为false(string componentConfig)
        => Assert.False(LayoutStateMatcher.Matches(new LayoutSnapshot(componentConfig, 0.75, 0.5), Expected()));

    [Theory]
    [InlineData(0.7505, true)]
    [InlineData(0.7495, true)]
    [InlineData(0.76, false)]
    [InlineData(0.74, false)]
    public void Matches_缩放差异在千分之一容差内才为true(double scale, bool expected)
        => Assert.Equal(expected, LayoutStateMatcher.Matches(new LayoutSnapshot("Default", scale, 0.5), Expected()));

    [Theory]
    [InlineData(0.5005, true)]
    [InlineData(0.4995, true)]
    [InlineData(0.51, false)]
    [InlineData(0.49, false)]
    public void Matches_透明度差异在千分之一容差内才为true(double opacity, bool expected)
        => Assert.Equal(expected, LayoutStateMatcher.Matches(new LayoutSnapshot("Default", 0.75, opacity), Expected()));

    [Fact]
    public void Matches_回读为空时返回false()
        => Assert.False(LayoutStateMatcher.Matches(null, Expected()));
}
