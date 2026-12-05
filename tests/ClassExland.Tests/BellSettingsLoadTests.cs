using ClassExland.Contracts;
using ClassExland.Features.Bell;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 2026-12-02 13:00 事故回归：bell-options.json 里枚举写成字符串（"ByBreak"），
/// 反序列化缺 JsonStringEnumConverter 时 Load 抛异常并回落到默认值，
/// 随后的 Save 会把默认值写回磁盘。这里锁定三个行为：
///   · 字符串枚举能读；
///   · 旧数字枚举也能读；
///   · 读取失败后 Save 绝不覆盖原文件。
/// </summary>
public class BellSettingsLoadTests
{
    private sealed class Paths : IPluginPaths
    {
        public Paths(string root) { Root = root; Directory.CreateDirectory(root); }
        public string Root { get; }
        public string ConfigDirectory => Root;
        public string BackupDirectory => Path.Combine(Root, "Backups");
        public string AuditLogPath => Path.Combine(Root, "audit.log");
        public string CacheDirectory => Path.Combine(Root, "Cache");
        public string Get(string relativeFileName) => Path.Combine(Root, relativeFileName);
    }

    private const string OptionsTemplate = """
    {
      "EnableBell": true,
      "DefaultPrepSeconds": 120,
      "ClassEndDelaySeconds": 120,
      "PreNoticeLeadSeconds": 60,
      "PreNoticeOverflow": 0,
      "MakeupWindowSeconds": 1800,
      "EnableHostStateOverride": true,
      "KeepAwake": true,
      "EnableBellSound": true,
      "BellSoundPath": "",
      "BellVolume": 0.8,
      "PreNoticeSoundEnabled": true,
      "PreNoticeSoundPath": "sounds/pre-notice.mp3",
      "PreNoticeVolume": 0.8,
      "DefaultPrepMode": {MODE},
      "BreakPrepRules": [
        { "breakMinutes": 10, "prepSeconds": 120 },
        { "breakMinutes": 15, "prepSeconds": 180 }
      ]
    }
    """;

    private static void Prepare(Paths paths, string options)
    {
        File.WriteAllText(paths.Get("bell.json"), "[]");
        File.WriteAllText(paths.Get("bell-options.json"), options);
    }

    [Fact]
    public void 字符串枚举ByBreak可读且Save后不丢()
    {
        var root = Path.Combine(Path.GetTempPath(), "cex-bell-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new Paths(root);
            Prepare(paths, OptionsTemplate.Replace("{MODE}", "\"ByBreak\""));
            var settings = new BellSettings(paths);
            Assert.True(settings.PreNoticeSoundEnabled);
            Assert.Equal(BellPrepMode.ByBreak, settings.DefaultPrepMode);

            settings.Reload();
            Assert.True(settings.PreNoticeSoundEnabled);
            Assert.Equal(BellPrepMode.ByBreak, settings.DefaultPrepMode);

            settings.Save();
            var text = File.ReadAllText(paths.Get("bell-options.json"));
            Assert.Contains("\"PreNoticeSoundEnabled\": true", text);
            Assert.Contains("ByBreak", text);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void 旧数字枚举1仍按ByBreak读取()
    {
        var root = Path.Combine(Path.GetTempPath(), "cex-bell-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new Paths(root);
            Prepare(paths, OptionsTemplate.Replace("{MODE}", "1"));
            var settings = new BellSettings(paths);
            Assert.Equal(BellPrepMode.ByBreak, settings.DefaultPrepMode);
            Assert.True(settings.PreNoticeSoundEnabled);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void 十分钟课间预告开关旧配置默认关闭且可保存恢复()
    {
        var root = Path.Combine(Path.GetTempPath(), "cex-bell-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new Paths(root);
            Prepare(paths, OptionsTemplate.Replace("{MODE}", "\"ByBreak\""));
            var settings = new BellSettings(paths);
            Assert.False(settings.EnablePreNoticeFor10MinuteBreaks);

            settings.EnablePreNoticeFor10MinuteBreaks = true;
            var reloaded = new BellSettings(new Paths(root));
            Assert.True(reloaded.EnablePreNoticeFor10MinuteBreaks);
            Assert.Contains("\"EnablePreNoticeFor10MinuteBreaks\": true",
                File.ReadAllText(paths.Get("bell-options.json")));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void 读取失败后Save不覆盖原文件()
    {
        var root = Path.Combine(Path.GetTempPath(), "cex-bell-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new Paths(root);
            const string broken = "{ \"DefaultPrepMode\": \"ByBreak\"";
            Prepare(paths, broken);
            var settings = new BellSettings(paths);
            settings.Save();
            Assert.Equal(broken, File.ReadAllText(paths.Get("bell-options.json")));

            // 文件修好后 Reload 仍能恢复正常（_loadFailed 随成功加载清除）
            File.WriteAllText(paths.Get("bell-options.json"),
                OptionsTemplate.Replace("{MODE}", "\"ByBreak\""));
            settings.Reload();
            Assert.Equal(BellPrepMode.ByBreak, settings.DefaultPrepMode);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
