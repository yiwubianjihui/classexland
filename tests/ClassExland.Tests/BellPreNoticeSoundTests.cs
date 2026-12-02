using ClassExland.Features.Bell;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 预备铃前 60 秒（PreClassNotice）独立提示音的路径解析测试。
/// 只验证纯逻辑：不加载音频设备、不实际播放，也不构造依赖宿主 IAudioService 的服务。
/// </summary>
public sealed class BellPreNoticeSoundTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cx-prenotice-" + Guid.NewGuid().ToString("N"));

    public BellPreNoticeSoundTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* 临时目录清理失败不影响断言 */ }
    }

    [Fact]
    public void 相对路径解析到配置目录下()
    {
        var actual = PreNoticeSoundPathResolver.Resolve(true, "sounds/pre-notice.mp3", _root);

        Assert.Equal(Path.Combine(_root, "sounds", "pre-notice.mp3"), actual);
    }

    [Fact]
    public void 开关关闭时不解析路径()
    {
        Assert.Null(PreNoticeSoundPathResolver.Resolve(false, "sounds/pre-notice.mp3", _root));
    }

    [Fact]
    public void 路径为空时返回空()
    {
        Assert.Null(PreNoticeSoundPathResolver.Resolve(true, "   ", _root));
        Assert.Null(PreNoticeSoundPathResolver.Resolve(true, null, _root));
    }

    [Fact]
    public void 绝对路径原样返回()
    {
        var absolute = Path.Combine(_root, "custom", "notice.mp3");

        Assert.Equal(absolute, PreNoticeSoundPathResolver.Resolve(true, absolute, _root));
    }

    [Fact]
    public void 音量越界会夹到零到一()
    {
        var settings = new BellSettings(new PluginPaths(_root));

        settings.PreNoticeVolume = 3.5;
        Assert.Equal(1d, settings.PreNoticeVolume);

        settings.PreNoticeVolume = -2;
        Assert.Equal(0d, settings.PreNoticeVolume);
    }

    [Fact]
    public void 配置字段能够保存并重新读取()
    {
        var settings = new BellSettings(new PluginPaths(_root));
        settings.PreNoticeSoundEnabled = true;
        settings.PreNoticeSoundPath = "sounds/pre-notice.mp3";
        settings.PreNoticeVolume = 0.45;

        var reloaded = new BellSettings(new PluginPaths(_root));

        Assert.True(reloaded.PreNoticeSoundEnabled);
        Assert.Equal("sounds/pre-notice.mp3", reloaded.PreNoticeSoundPath);
        Assert.Equal(0.45, reloaded.PreNoticeVolume, 3);
    }

    [Fact]
    public void 预备铃文件_相对路径按配置目录解析且绝对路径原样()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cex-bell-path-" + Guid.NewGuid().ToString("N"));
        try
        {
            var relative = BellSoundPathResolver.Resolve("sounds/prep-bell.wav", dir);
            Assert.Equal(Path.GetFullPath(Path.Combine(dir, "sounds", "prep-bell.wav")), relative);

            var absolute = Path.Combine(dir, "bell.wav");
            Assert.Equal(Path.GetFullPath(absolute), BellSoundPathResolver.Resolve(absolute, dir));

            Assert.Null(BellSoundPathResolver.Resolve("", dir));
            Assert.Null(BellSoundPathResolver.Resolve(null, dir));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
