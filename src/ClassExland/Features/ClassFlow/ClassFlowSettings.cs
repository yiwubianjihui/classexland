using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassExland.Features.ClassFlow;

/// <summary>连堂：第 <see cref="ClassIndex"/> 节与下一节之间不放学，保持上课态。</summary>
public sealed class ConsecutiveClassLink
{
    /// <summary>0=周日 … 6=周六，与宿主 <c>TimeRule.WeekDay</c> 一致。</summary>
    [JsonPropertyName("Weekday")]
    public int Weekday { get; set; }

    /// <summary>当天第几节（从 1 开始，只数上课段）。</summary>
    [JsonPropertyName("ClassIndex")]
    public int ClassIndex { get; set; }
}

/// <summary>晚辅导：一节长课在 <see cref="SplitTime"/> 处分为「做题段 / 讲课段」。</summary>
public sealed class TutoringBlock
{
    [JsonPropertyName("Weekday")]
    public int Weekday { get; set; }

    [JsonPropertyName("ClassIndex")]
    public int ClassIndex { get; set; }

    /// <summary>分段时刻（HH:mm 或 HH:mm:ss），必须落在这一节之内。</summary>
    [JsonPropertyName("SplitTime")]
    public string SplitTime { get; set; } = "";
}

/// <summary>连堂与晚辅导的配置；落盘为配置目录下的 <c>class-flow.json</c>。</summary>
public sealed class ClassFlowSettings
{
    [JsonPropertyName("Enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("ConsecutiveEnabled")]
    public bool ConsecutiveEnabled { get; set; } = true;

    /// <summary>连堂衔接处的短提示文案；不会遮罩，也不会切换界面。</summary>
    [JsonPropertyName("ConsecutiveText")]
    public string ConsecutiveText { get; set; } = "继续上课，请保持安静";

    /// <summary>连堂衔接处遮罩上的大字；留空则只显示横幅。</summary>
    [JsonPropertyName("ConsecutiveMaskText")]
    public string ConsecutiveMaskText { get; set; } = "继续上课";

    [JsonPropertyName("ConsecutiveLinks")]
    public List<ConsecutiveClassLink> ConsecutiveLinks { get; set; } = new();

    [JsonPropertyName("TutoringEnabled")]
    public bool TutoringEnabled { get; set; } = true;

    /// <summary>晚辅导分段处的短提示文案。</summary>
    [JsonPropertyName("TutoringText")]
    public string TutoringText { get; set; } = "做题时间结束，开始讲课";

    /// <summary>晚辅导分段处遮罩上的大字；留空则只显示横幅。</summary>
    [JsonPropertyName("TutoringMaskText")]
    public string TutoringMaskText { get; set; } = "开始讲课";

    [JsonPropertyName("TutoringBlocks")]
    public List<TutoringBlock> TutoringBlocks { get; set; } = new();

    /// <summary>提示条显示秒数。</summary>
    [JsonPropertyName("NoticeSeconds")]
    public int NoticeSeconds { get; set; } = 8;

    /// <summary>遮罩大字显示秒数；0 表示不显示遮罩。宿主遮罩文字淡入有 0.2 秒延迟，低于 1 秒会看不到字。</summary>
    [JsonPropertyName("MaskSeconds")]
    public int MaskSeconds { get; set; } = 3;

    /// <summary>连堂与晚辅导期间不弹下课值日提醒。</summary>
    [JsonPropertyName("SuppressDutyReminder")]
    public bool SuppressDutyReminder { get; set; } = true;

    public bool IsConsecutive(int weekday, int classIndex)
        => Enabled && ConsecutiveEnabled
           && ConsecutiveLinks.Any(link => link.Weekday == weekday && link.ClassIndex == classIndex);

    /// <summary>该节是否属于「连堂的第二段」——此时不生成预备铃与上课提示。</summary>
    public bool IsContinuation(int weekday, int classIndex)
        => classIndex > 1 && IsConsecutive(weekday, classIndex - 1);

    /// <summary>取这一节晚辅导的分段时刻；未配置返回 null。</summary>
    public TimeSpan? GetTutoringSplit(int weekday, int classIndex)
    {
        if (!Enabled || !TutoringEnabled) return null;
        var block = TutoringBlocks.FirstOrDefault(b => b.Weekday == weekday && b.ClassIndex == classIndex);
        if (block is null) return null;
        return TryParseTime(block.SplitTime, out var split) ? split : null;
    }

    public static bool TryParseTime(string? text, out TimeSpan value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length is < 2 or > 3) return false;
        if (!int.TryParse(parts[0], out var hours) || hours is < 0 or > 23) return false;
        if (!int.TryParse(parts[1], out var minutes) || minutes is < 0 or > 59) return false;
        var seconds = 0;
        if (parts.Length == 3 && (!int.TryParse(parts[2], out seconds) || seconds is < 0 or > 59)) return false;
        value = new TimeSpan(hours, minutes, seconds);
        return true;
    }
}

public sealed class ClassFlowSettingsStore
{
    public const string FileName = "class-flow.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _path;

    public ClassFlowSettingsStore(string path) => _path = path;

    public string Path => _path;

    private ClassFlowSettings? _cached;
    private DateTime _cachedWriteUtc;
    private long _cachedLength = -1;
    private readonly object _cacheGate = new();

    public ClassFlowSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new ClassFlowSettings();
            var info = new FileInfo(_path);
            lock (_cacheGate)
            {
                // 预备铃时间轴每秒都会读一次签名（含本文件）；按 mtime+长度缓存，
                // 避免每秒一次磁盘读取在教室机上造成可感知的卡顿。
                if (_cached is not null
                    && info.LastWriteTimeUtc == _cachedWriteUtc
                    && info.Length == _cachedLength)
                    return _cached;
                var loaded = JsonSerializer.Deserialize<ClassFlowSettings>(File.ReadAllText(_path), Options)
                             ?? new ClassFlowSettings();
                _cached = loaded;
                _cachedWriteUtc = info.LastWriteTimeUtc;
                _cachedLength = info.Length;
                return loaded;
            }
        }
        catch
        {
            // 配置坏了就当作「没有任何连堂/晚辅导」，宁可少提示也不要错误地压制下课。
            return new ClassFlowSettings { Enabled = false };
        }
    }

    public void Save(ClassFlowSettings settings)
    {
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
            File.Move(temp, _path, true);
            lock (_cacheGate)
            {
                _cached = settings;
                try
                {
                    var info = new FileInfo(_path);
                    _cachedWriteUtc = info.LastWriteTimeUtc;
                    _cachedLength = info.Length;
                }
                catch
                {
                    _cached = null;
                }
            }
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
