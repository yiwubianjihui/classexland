using System.Text;
using ClassExland.Features.Bell;
using Xunit;

namespace ClassExland.Tests;

public sealed class BuiltInBellSoundsTests
{
    [Fact]
    public void 内置铃声包含全部二十二个指定名称()
    {
        Assert.Equal(
            ["我和我的祖国", "春日影（MyGO!!!!!）", "春日影（CRYCHIC）", "枫", "红尘客栈", "希望与梦想之原", "打上花火", "反乌托邦", "The Magnificent Seven", "兰亭序", "冬（维瓦尔第）", "晨曲", "晴天", "月茶会", "江南", "爱在西元前", "相遇天使", "轻飘飘时间", "雨（久石让）", "书店女孩", "发如雪", "冰冰冰"],
            BuiltInBellSounds.All.Select(sound => sound.Name));
        Assert.Equal(22, BuiltInBellSounds.All.Count);
        Assert.Equal("builtin:春日影（MyGO!!!!!）", BuiltInBellSounds.GetPath("春日影（MyGO!!!!!）"));
    }

    [Theory]
    [InlineData("builtin:我和我的祖国", "我和我的祖国")]
    [InlineData("builtin:春日影", "春日影（MyGO!!!!!）")]
    [InlineData("builtin:春日影（MyGO!!!!!）", "春日影（MyGO!!!!!）")]
    [InlineData("builtin:春日影（CRYCHIC）", "春日影（CRYCHIC）")]
    [InlineData("builtin:书店女孩", "书店女孩")]
    [InlineData("  builtin:春日影  ", "春日影（MyGO!!!!!）")]
    public void 能解析内置铃声路径(string path, string expected)
    {
        Assert.True(BuiltInBellSounds.TryParse(path, out var sound));
        Assert.Equal(expected, sound.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sounds/pre-notice.mp3")]
    [InlineData("builtin:不存在")]
    public void 自定义或无效路径不会误判为内置铃声(string? path)
    {
        Assert.False(BuiltInBellSounds.TryParse(path, out _));
    }

    public static TheoryData<string> AllNames => new()
    {
        "我和我的祖国", "春日影（MyGO!!!!!）", "春日影（CRYCHIC）", "枫", "红尘客栈",
        "希望与梦想之原", "打上花火", "反乌托邦", "The Magnificent Seven", "兰亭序",
        "冬（维瓦尔第）", "晨曲", "晴天", "月茶会", "江南", "爱在西元前", "相遇天使",
        "轻飘飘时间", "雨（久石让）", "书店女孩", "发如雪", "冰冰冰"
    };

    [Theory]
    [MemberData(nameof(AllNames))]
    public void 内置铃声资源可读取且为Mp3(string name)
    {
        var sound = Assert.Single(BuiltInBellSounds.All, item => item.Name == name);
        Assert.True(BuiltInBellSounds.TryParse(BuiltInBellSounds.GetPath(name), out var parsed));
        Assert.Equal(name, parsed.Name);
        using var stream = BuiltInBellSounds.OpenRead(sound);
        var header = new byte[3];
        Assert.Equal(3, stream.Read(header));
        Assert.Equal("ID3", Encoding.ASCII.GetString(header));
        // 内置铃声多为完整副歌；「冰冰冰」是 32 KB 的短提示音，下限放到 20 KB。
        Assert.True(stream.Length > 20_000);
    }

    [Fact]
    public void 路径解析器保留内置铃声标记()
    {
        Assert.Equal(
            "builtin:春日影",
            PreNoticeSoundPathResolver.Resolve(true, "builtin:春日影", "unused"));
        Assert.Equal(
            "builtin:我和我的祖国",
            BellSoundPathResolver.Resolve("builtin:我和我的祖国", "unused"));
    }
}
