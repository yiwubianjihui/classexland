using System;
using System.Collections.Generic;
using ClassExland.Features.Bell;
using Xunit;

namespace ClassExland.Tests;

public class BellSoundRandomizerTests
{
    [Fact]
    public void 关闭时返回空_调用方继续用固定路径()
        => Assert.Null(BellSoundRandomizer.Pick(false, new[] { "builtin:晴天" }, new Random(1)));

    [Fact]
    public void 候选池为空时退化为全部内置铃声()
    {
        var picked = BellSoundRandomizer.Pick(true, Array.Empty<string>(), new Random(7));

        Assert.NotNull(picked);
        Assert.Contains(picked, BellSoundRandomizer.AllBuiltInPaths);
    }

    [Fact]
    public void 候选池非空时只从池内选择且过滤空白重复项()
    {
        var pool = new List<string> { "builtin:晴天", "  ", "builtin:晴天", "sounds/a.mp3" };

        var picked = BellSoundRandomizer.Pick(true, pool, new Random(3));

        Assert.True(picked is "builtin:晴天" or "sounds/a.mp3");
        for (var seed = 0; seed < 20; seed++)
        {
            var candidate = BellSoundRandomizer.Pick(true, pool, new Random(seed));
            Assert.False(string.IsNullOrWhiteSpace(candidate));
        }
    }

    [Fact]
    public void 同一种子可复现便于排查()
    {
        var a = BellSoundRandomizer.Pick(true, BellSoundRandomizer.AllBuiltInPaths, new Random(42));
        var b = BellSoundRandomizer.Pick(true, BellSoundRandomizer.AllBuiltInPaths, new Random(42));

        Assert.Equal(a, b);
    }
}
