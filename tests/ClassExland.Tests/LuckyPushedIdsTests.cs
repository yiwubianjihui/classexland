using ClassExland.Features.Lucky;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 推送 id 去重集合（Task E4）。旧写法 Add 之后立刻 Clear 整个集合，等于把刚登记的那条也清掉，
/// 第 201 次推送后同一次抽选可以再播一遍。
/// </summary>
public class LuckyPushedIdsTests
{
    [Fact]
    public void 首次登记放行_重复登记拦截()
    {
        var ids = new LuckyPushedIds();
        Assert.True(ids.Register("draw-1"));
        Assert.False(ids.Register("draw-1"));
        Assert.Equal(1, ids.Count);
    }

    [Fact]
    public void 没有id时无从去重_照常广播()
    {
        var ids = new LuckyPushedIds();
        Assert.True(ids.Register(null));
        Assert.True(ids.Register("  "));
        Assert.Equal(0, ids.Count);
    }

    [Fact]
    public void 超上限只丢最旧_最新一条仍被记住()
    {
        var ids = new LuckyPushedIds(cap: 3);
        foreach (var id in new[] { "a", "b", "c", "d" }) Assert.True(ids.Register(id));

        Assert.Equal(3, ids.Count);
        Assert.False(ids.Contains("a"));
        Assert.True(ids.Contains("d"));
        Assert.False(ids.Register("d"));     // 关键：旧实现在这里会放行，于是同一次抽选播两遍
        Assert.True(ids.Register("e"));
    }

    [Fact]
    public void 淘汰按登记顺序而不是整表清空()
    {
        var ids = new LuckyPushedIds(cap: 2);
        ids.Register("a");
        ids.Register("b");
        ids.Register("c");                    // 挤掉 a，b/c 留下
        Assert.False(ids.Contains("a"));
        Assert.True(ids.Contains("b"));
        Assert.True(ids.Contains("c"));
        Assert.True(ids.Register("a"));       // a 已出局，可以重新登记
    }

    [Fact]
    public void 清空后重新计数()
    {
        var ids = new LuckyPushedIds(cap: 5);
        ids.Register("a");
        ids.Clear();
        Assert.Equal(0, ids.Count);
        Assert.True(ids.Register("a"));
    }
}
