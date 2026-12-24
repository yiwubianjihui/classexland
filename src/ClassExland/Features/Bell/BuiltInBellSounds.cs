namespace ClassExland.Features.Bell;

public sealed record BuiltInBellSound(string Name, string ResourceName);

public static class BuiltInBellSounds
{
    public const string Prefix = "builtin:";

    private static readonly BuiltInBellSound[] Sounds =
    [
        new("我和我的祖国", "ClassExland.Assets.Sounds.WoHeWoDeZuGuo.mp3"),
        new("春日影（MyGO!!!!!）", "ClassExland.Assets.Sounds.ChunRiYing.mp3"),
        new("春日影（CRYCHIC）", "ClassExland.Assets.Sounds.ChunRiYingCrychic.mp3"),
        new("枫", "ClassExland.Assets.Sounds.Feng.mp3"),
        new("红尘客栈", "ClassExland.Assets.Sounds.HongChenKeZhan.mp3"),
        new("希望与梦想之原", "ClassExland.Assets.Sounds.XiWangYuMengXiangZhiYuan.mp3"),
        new("打上花火", "ClassExland.Assets.Sounds.DaShangHuaHuo.mp3"),
        new("反乌托邦", "ClassExland.Assets.Sounds.FanWuTuoBang.mp3"),
        new("The Magnificent Seven", "ClassExland.Assets.Sounds.TheMagnificentSeven.mp3"),
        new("兰亭序", "ClassExland.Assets.Sounds.LanTingXu.mp3"),
        new("冬（维瓦尔第）", "ClassExland.Assets.Sounds.DongVivaldi.mp3"),
        new("晨曲", "ClassExland.Assets.Sounds.ChenQu.mp3"),
        new("晴天", "ClassExland.Assets.Sounds.QingTian.mp3"),
        new("月茶会", "ClassExland.Assets.Sounds.YueChaHui.mp3"),
        new("江南", "ClassExland.Assets.Sounds.JiangNan.mp3"),
        new("爱在西元前", "ClassExland.Assets.Sounds.AiZaiXiYuanQian.mp3"),
        new("相遇天使", "ClassExland.Assets.Sounds.XiangYuTianShi.mp3"),
        new("轻飘飘时间", "ClassExland.Assets.Sounds.QingPiaoPiaoShiJian.mp3"),
        new("雨（久石让）", "ClassExland.Assets.Sounds.YuJiuShiRang.mp3"),
        new("书店女孩", "ClassExland.Assets.Sounds.ShuDianNvHai.mp3"),
        new("发如雪", "ClassExland.Assets.Sounds.FaRuXue.mp3"),
        new("冰冰冰", "ClassExland.Assets.Sounds.BingBingBing.mp3")
    ];

    public static IReadOnlyList<BuiltInBellSound> All => Sounds;

    public static string GetPath(string name) => Prefix + name;

    /// <summary>旧显示名的兼容别名：1.1.0.4 把「春日影」改名为「春日影（MyGO!!!!!）」，旧配置仍可解析。</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["春日影"] = "春日影（MyGO!!!!!）"
    };

    public static bool TryParse(string? configuredPath, out BuiltInBellSound sound)
    {
        var path = configuredPath?.Trim();
        if (path is not null && path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = path[Prefix.Length..];
            if (Aliases.TryGetValue(name, out var aliased)) name = aliased;
            foreach (var candidate in Sounds)
            {
                if (string.Equals(candidate.Name, name, StringComparison.Ordinal))
                {
                    sound = candidate;
                    return true;
                }
            }
        }

        sound = null!;
        return false;
    }

    /// <summary>把配置里的内置路径或文件路径转成用于提示展示的曲名。</summary>
    public static string DisplayNameOf(string? configuredPath)
    {
        var path = configuredPath?.Trim();
        if (string.IsNullOrEmpty(path)) return "";
        if (TryParse(path, out var sound)) return sound.Name;
        try { return Path.GetFileNameWithoutExtension(path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)); }
        catch { return path; }
    }

    public static Stream OpenRead(BuiltInBellSound sound)
    {
        var stream = typeof(BuiltInBellSounds).Assembly.GetManifestResourceStream(sound.ResourceName);
        return stream ?? throw new InvalidOperationException($"缺少内置铃声资源：{sound.Name}");
    }
}
