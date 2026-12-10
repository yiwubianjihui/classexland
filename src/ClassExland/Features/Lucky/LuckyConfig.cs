using System.Text.Json;
using System.Text.Json.Serialization;
using ClassExland.Contracts;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.Lucky;

/// <summary>
/// LuckyPicker 联动配置（lucky.json）。
///
/// 两个真实文件位置来自 LuckyPicker 源码（desktop/History.cs、desktop/LuckyPicker.cs）：
///   · 抽选记录：%LOCALAPPDATA%\LuckyPicker\history.json
///   · 名单：    %ProgramData%\LuckyPicker\students.json
/// 用户也可以手工指定路径（便携版放在程序目录时会不一样）。
/// </summary>
public sealed class LuckyConfig
{
    /// <summary>总开关。关掉后不读文件、不广播。</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>LuckyPicker 抽选记录文件；留空时用 %LOCALAPPDATA%\LuckyPicker\history.json。</summary>
    public string HistoryPath { get; set; } = "";

    /// <summary>轮询间隔（秒）。LuckyPicker 是独立程序，没有 IPC，只能靠看文件变化。</summary>
    public int PollIntervalSeconds { get; set; } = 2;

    /// <summary>蓝色遮罩显示人名的时长（秒）。宿主淡入有 0.2 秒延迟，至少 1 秒文字才看得见。</summary>
    public int MaskDurationSeconds { get; set; } = 3;

    /// <summary>遮罩之后横幅正文的时长（秒）。默认 5 秒，避免长时间挡住课表。</summary>
    public int OverlayDurationSeconds { get; set; } = 5;

    /// <summary>正文文案模板，{names} 会替换成抽到的名字（遮罩上直接显示人名）。</summary>
    public string OverlayTemplate { get; set; } = "抽到了：{names}";

    /// <summary>
    /// 横幅是否用完整时长显示。默认 false：横幅只闪现约 1 秒就退场，不挡课表。
    /// 注意宿主的 MainWindowLine 会无条件解引用 MaskContent，所以横幅本身无法完全不发。
    /// </summary>
    public bool EnableMask { get; set; } = false;

    /// <summary>遮罩左侧图标（Fluent 图标字形）。</summary>
    public string MaskLeftIcon { get; set; } = "\uE823";

    /// <summary>遮罩右侧图标；留空则不显示右侧图标。</summary>
    public string MaskRightIcon { get; set; } = "";

    /// <summary>是否朗读（走宿主已装的语音引擎）。</summary>
    public bool EnableSpeech { get; set; } = false;

    /// <summary>启动时忽略已有的历史，只广播之后新产生的记录。</summary>
    public bool SkipExistingOnStart { get; set; } = true;

    /// <summary>副本：缓存对象不能直接交给调用方改（设置页会先改再校验）。</summary>
    public LuckyConfig Clone() => new()
    {
        Enabled = Enabled,
        HistoryPath = HistoryPath,
        PollIntervalSeconds = PollIntervalSeconds,
        MaskDurationSeconds = MaskDurationSeconds,
        OverlayDurationSeconds = OverlayDurationSeconds,
        OverlayTemplate = OverlayTemplate,
        EnableMask = EnableMask,
        MaskLeftIcon = MaskLeftIcon,
        MaskRightIcon = MaskRightIcon,
        EnableSpeech = EnableSpeech,
        SkipExistingOnStart = SkipExistingOnStart
    };

    public static LuckyConfig Sanitize(LuckyConfig? raw)
    {
        var c = raw ?? new LuckyConfig();
        c.HistoryPath = (c.HistoryPath ?? "").Trim();
        c.PollIntervalSeconds = c.PollIntervalSeconds is < 1 or > 600 ? 2 : c.PollIntervalSeconds;
        c.MaskDurationSeconds = c.MaskDurationSeconds is < 1 or > 30 ? 3 : c.MaskDurationSeconds;
        c.OverlayDurationSeconds = c.OverlayDurationSeconds is < 1 or > 60 ? 5 : c.OverlayDurationSeconds;
        c.OverlayTemplate = string.IsNullOrWhiteSpace(c.OverlayTemplate) ? "抽到了：{names}" : c.OverlayTemplate;
        c.MaskLeftIcon = c.MaskLeftIcon ?? "\uE823";
        c.MaskRightIcon = c.MaskRightIcon ?? "";
        return c;
    }

    /// <summary>实际使用的历史文件路径。</summary>
    public string ResolveHistoryPath()
    {
        if (!string.IsNullOrWhiteSpace(HistoryPath)) return HistoryPath;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LuckyPicker", "history.json");
    }
}

/// <summary>LuckyPicker history.json 里的一条记录（两版 LuckyPicker 格式一致）。</summary>
public sealed class LuckyHistoryEntry
{
    [JsonPropertyName("time")]
    public string Time { get; set; } = "";

    /// <summary>单人时是名字；连抽时是「连抽： A、B、C」这样的整串。</summary>
    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("classId")]
    public string ClassId { get; set; } = "";
}

public sealed class LuckyConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _cacheGate = new();
    private LuckyConfig? _cached;
    private DateTime _cachedWriteUtc;
    private long _cachedLength = -1;

    public LuckyConfigStore(IPluginPaths paths)
    {
        _path = paths.Get(ConfigFiles.Lucky);
    }

    public string ConfigPath => _path;

    public LuckyConfig Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                var defaults = LuckyConfig.Sanitize(new LuckyConfig());
                Save(defaults);
                return defaults;
            }

            var info = new FileInfo(_path);
            lock (_cacheGate)
            {
                // 广播服务每秒 tick 都要读开关与时长，不能每秒读盘+反序列化（照 ClassFlowSettingsStore）。
                if (_cached is not null
                    && info.LastWriteTimeUtc == _cachedWriteUtc
                    && info.Length == _cachedLength)
                    return _cached.Clone();
            }

            var loaded = LuckyConfig.Sanitize(
                JsonSerializer.Deserialize<LuckyConfig>(File.ReadAllText(_path), JsonOptions));
            lock (_cacheGate)
            {
                _cached = loaded;
                _cachedWriteUtc = info.LastWriteTimeUtc;
                _cachedLength = info.Length;
            }
            return loaded.Clone();
        }
        catch
        {
            // 配置坏了也不能让插件崩，退回默认（关闭状态）。
            lock (_cacheGate) _cached = null;
            return LuckyConfig.Sanitize(new LuckyConfig());
        }
    }

    public bool Save(LuckyConfig config)
    {
        try
        {
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(LuckyConfig.Sanitize(config), JsonOptions));
            File.Move(tmp, _path, overwrite: true);
            lock (_cacheGate)
            {
                _cached = null;      // 交给下次 Load 重新解析，避免同 mtime 下同长度读到旧值
                _cachedLength = -1;
            }
            return true;
        }
        catch
        {
            lock (_cacheGate) _cached = null;
            return false;
        }
    }
}
