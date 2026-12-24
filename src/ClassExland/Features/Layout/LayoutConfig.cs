using System.Text.Json;
using ClassExland.Contracts;

namespace ClassExland.Features.Layout;

/// <summary>
/// LayoutModule 的可配置参数。默认值：上课紧凑布局 Default/0.75/0.5，下课完整布局 offclass/1/0.7。
/// 上课缩放 0.75 为 2026-11-30 用户要求（原 0.7）。
/// </summary>
public sealed class LayoutConfig
{
    /// <summary>是否启用界面自动切换。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>上课（预备铃起）使用的组件配置名。</summary>
    public string ClassComponentConfig { get; set; } = "Default";

    public double ClassScale { get; set; } = 0.75;
    public double ClassOpacity { get; set; } = 0.5;

    /// <summary>实际预备铃前多少秒提前切到上课布局；0 表示关闭提前切换，范围 0-600。</summary>
    public int PrepareLayoutSwitchLeadSeconds { get; set; } = 60;

    /// <summary>下课使用的组件配置名。</summary>
    public string BreakComponentConfig { get; set; } = "offclass";

    public double BreakScale { get; set; } = 1.0;
    public double BreakOpacity { get; set; } = 0.7;

    /// <summary>推荐宿主自动化片段的下课延迟 D（秒），范围 0-300，默认 120；插件实际延迟由 bell-options.json 控制。</summary>
    public int ClassEndDelaySeconds { get; set; } = 120;

    /// <summary>晚间食最后 N 秒进入「右上角仅倒计时」紧凑模式（默认开启）。</summary>
    public bool DinnerCompactEnabled { get; set; } = true;

    /// <summary>提前多少秒进入紧凑模式（默认 300 = 最后 5 分钟）。</summary>
    public int DinnerCompactLeadSeconds { get; set; } = 300;

    /// <summary>紧凑模式使用的组件配置名（只含大号倒计时）。</summary>
    public string DinnerCompactComponentConfig { get; set; } = "dinnerbreak-countdown";

    public double DinnerCompactScale { get; set; } = 0.6;
    public double DinnerCompactOpacity { get; set; } = 0.9;

    /// <summary>宿主主窗口停靠位置（0 左上 / 1 中上 / 2 右上 / 3 左下 / 4 中下 / 5 右下）。</summary>
    public int DinnerCompactDockLocation { get; set; } = 2;

    /// <summary>
    /// 是否每 5 秒回读宿主真实布局，发现被外部改动时自动纠正回目标。
    /// 关闭后对账只比较插件缓存的当前目标，不再读取宿主状态。
    /// </summary>
    public bool VerifyHostState { get; set; } = true;

    /// <summary>
    /// 命名布局配置。锚点使用 TimeLayoutItem 的稳定 Id（class:&lt;guid&gt; / break:&lt;guid&gt;），
    /// 不使用包含开始/结束时间的显示键。旧配置没有此字段时保持为空。
    /// </summary>
    public Dictionary<string, LayoutTarget> Targets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>按星期与时间段切换的布局规则；时间规则优先于稳定锚点。</summary>
    public List<LayoutTimeRule> TimeRules { get; set; } = new();

    /// <summary>
    /// 复制一份可安全改动的副本。设置页在保存前会直接编辑 Load() 返回的对象，
    /// 缓存必须与调用方隔离，否则一次「校验失败但已改字段」的编辑会通过缓存直接影响对账。
    /// Targets/TimeRules 只复制容器：调用方整体替换，不逐字段改元素。
    /// </summary>
    public LayoutConfig Clone() => new()
    {
        Enabled = Enabled,
        ClassComponentConfig = ClassComponentConfig,
        ClassScale = ClassScale,
        ClassOpacity = ClassOpacity,
        PrepareLayoutSwitchLeadSeconds = PrepareLayoutSwitchLeadSeconds,
        BreakComponentConfig = BreakComponentConfig,
        BreakScale = BreakScale,
        BreakOpacity = BreakOpacity,
        ClassEndDelaySeconds = ClassEndDelaySeconds,
        DinnerCompactEnabled = DinnerCompactEnabled,
        DinnerCompactLeadSeconds = DinnerCompactLeadSeconds,
        DinnerCompactComponentConfig = DinnerCompactComponentConfig,
        DinnerCompactScale = DinnerCompactScale,
        DinnerCompactOpacity = DinnerCompactOpacity,
        DinnerCompactDockLocation = DinnerCompactDockLocation,
        VerifyHostState = VerifyHostState,
        Targets = new Dictionary<string, LayoutTarget>(Targets, StringComparer.OrdinalIgnoreCase),
        TimeRules = new List<LayoutTimeRule>(TimeRules)
    };

    public static LayoutConfig Sanitize(LayoutConfig? raw)
    {
        var c = raw ?? new LayoutConfig();
        c.ClassComponentConfig = string.IsNullOrWhiteSpace(c.ClassComponentConfig) ? "Default" : c.ClassComponentConfig.Trim();
        c.BreakComponentConfig = string.IsNullOrWhiteSpace(c.BreakComponentConfig) ? "offclass" : c.BreakComponentConfig.Trim();
        c.ClassScale = Clamp(c.ClassScale, 0.1, 3.0, 0.75);
        c.BreakScale = Clamp(c.BreakScale, 0.1, 3.0, 1.0);
        c.ClassOpacity = Clamp(c.ClassOpacity, 0.05, 1.0, 0.5);
        c.BreakOpacity = Clamp(c.BreakOpacity, 0.05, 1.0, 0.7);
        c.PrepareLayoutSwitchLeadSeconds = Clamp(c.PrepareLayoutSwitchLeadSeconds, 0, 600, 60);
        c.ClassEndDelaySeconds = Clamp(c.ClassEndDelaySeconds, 0, 300, 120);
        c.DinnerCompactComponentConfig = string.IsNullOrWhiteSpace(c.DinnerCompactComponentConfig)
            ? "dinnerbreak-countdown" : c.DinnerCompactComponentConfig.Trim();
        c.DinnerCompactLeadSeconds = Math.Clamp(c.DinnerCompactLeadSeconds <= 0 ? 300 : c.DinnerCompactLeadSeconds, 30, 1800);
        c.DinnerCompactScale = ClampDouble(c.DinnerCompactScale, 0.1, 3.0, 0.6);
        c.DinnerCompactOpacity = ClampDouble(c.DinnerCompactOpacity, 0.05, 1.0, 0.9);
        c.DinnerCompactDockLocation = Math.Clamp(c.DinnerCompactDockLocation, 0, 5);
        c.Targets = SanitizeTargets(c.Targets);
        c.TimeRules = SanitizeTimeRules(c.TimeRules, c.Targets);
        return c;
    }

    private static Dictionary<string, LayoutTarget> SanitizeTargets(Dictionary<string, LayoutTarget>? targets)
    {
        var clean = new Dictionary<string, LayoutTarget>(StringComparer.OrdinalIgnoreCase);
        if (targets is null) return clean;

        // 先排序，保证仅大小写不同的重复名称不会因反序列化顺序不同而选中不同配置。
        foreach (var pair in targets.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var name = (pair.Key ?? "").Trim();
            if (name.Length == 0 || LayoutPolicy.IsBuiltInTarget(name) || pair.Value is null) continue;
            clean.TryAdd(name, LayoutTarget.Sanitize(pair.Value));
        }
        return clean;
    }

    private static List<LayoutTimeRule> SanitizeTimeRules(
        List<LayoutTimeRule>? rules,
        IReadOnlyDictionary<string, LayoutTarget> targets)
    {
        var clean = new List<LayoutTimeRule>();
        if (rules is null) return clean;
        foreach (var rule in rules.Take(32))
        {
            if (rule is null || rule.EndTime <= rule.StartTime) continue;
            var target = LayoutPolicy.ResolveCommandTarget(rule.Target,
                new LayoutConfig { Targets = new Dictionary<string, LayoutTarget>(targets, StringComparer.OrdinalIgnoreCase) });
            if (!target.Ok) continue;
            var days = (rule.DaysOfWeek ?? Array.Empty<DayOfWeek>())
                .Where(day => day is >= DayOfWeek.Sunday and <= DayOfWeek.Saturday)
                .Distinct()
                .OrderBy(day => day)
                .ToArray();
            if (days.Length == 0) continue;
            clean.Add(new LayoutTimeRule
            {
                Name = (rule.Name ?? "").Trim(),
                Enabled = rule.Enabled,
                Target = target.Target,
                StartTime = rule.StartTime,
                EndTime = rule.EndTime,
                DaysOfWeek = days
            });
        }
        return clean;
    }

    private static int Clamp(int value, int min, int max, int fallback)
        => value < min || value > max ? fallback : value;

    private static double Clamp(double value, double min, double max, double fallback)
        => double.IsNaN(value) || value < min || value > max ? fallback : value;

    private static double ClampDouble(double value, double min, double max, double fallback)
        => double.IsNaN(value) || value < min || value > max ? fallback : value;
}

/// <summary>指定星期与时间段内切换到目标布局；结束时间不包含在内。</summary>
public sealed class LayoutTimeRule
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Target { get; set; } = "class";
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public IReadOnlyList<DayOfWeek> DaysOfWeek { get; set; } = Array.Empty<DayOfWeek>();
}

/// <summary>一套命名布局及其稳定时间轴锚点。</summary>
public sealed class LayoutTarget
{
    public string ComponentConfig { get; set; } = "Default";
    public double Scale { get; set; } = 1.0;
    public double Opacity { get; set; } = 1.0;
    public IReadOnlyList<string> Anchors { get; set; } = Array.Empty<string>();

    internal static LayoutTarget Sanitize(LayoutTarget target)
    {
        var anchors = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawAnchor in target.Anchors ?? Array.Empty<string>())
        {
            var anchor = (rawAnchor ?? "").Trim();
            if (LayoutPolicy.IsStableAnchor(anchor)) anchors.Add(anchor);
        }

        return new LayoutTarget
        {
            ComponentConfig = string.IsNullOrWhiteSpace(target.ComponentConfig)
                ? "Default"
                : target.ComponentConfig.Trim(),
            Scale = ClampNumber(target.Scale, 0.1, 3.0, 1.0),
            Opacity = ClampNumber(target.Opacity, 0.05, 1.0, 1.0),
            Anchors = anchors.ToArray()
        };
    }

    private static double ClampNumber(double value, double min, double max, double fallback)
        => double.IsNaN(value) || value < min || value > max ? fallback : value;
}

/// <summary>layout.json 的读写。使用独立文件，不触碰 Automations/Default.json。</summary>
public sealed class LayoutConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _cacheGate = new();
    private LayoutConfig? _cached;
    private DateTime _cachedWriteUtc;
    private long _cachedLength = -1;

    public LayoutConfigStore(IPluginPaths paths)
    {
        _path = paths.Get(ConfigFiles.Layout);
    }

    public string Path => _path;

    public LayoutConfig Load()
    {
        try
        {
            if (!File.Exists(_path)) return LayoutConfig.Sanitize(new LayoutConfig());
            var info = new FileInfo(_path);
            lock (_cacheGate)
            {
                // 布局对账每秒读一次配置（宿主 tick + 兜底循环 + 铃点事件）。按 mtime+长度缓存解析结果，
                // 避免每秒读盘+反序列化在教室机上产生可感知开销；文件被远端同步改写后仍会立即失效。
                if (_cached is not null
                    && info.LastWriteTimeUtc == _cachedWriteUtc
                    && info.Length == _cachedLength)
                    return _cached.Clone();
            }

            var json = File.ReadAllText(_path);
            var cfg = LayoutConfig.Sanitize(JsonSerializer.Deserialize<LayoutConfig>(json, JsonOptions));
            lock (_cacheGate)
            {
                _cached = cfg;
                _cachedWriteUtc = info.LastWriteTimeUtc;
                _cachedLength = info.Length;
            }
            return cfg.Clone();
        }
        catch
        {
            // 配置损坏时退回默认值，绝不因配置问题导致插件被禁用。
            lock (_cacheGate) _cached = null;
            return LayoutConfig.Sanitize(new LayoutConfig());
        }
    }

    public bool TrySave(LayoutConfig config)
    {
        try
        {
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(LayoutConfig.Sanitize(config), JsonOptions));
            File.Move(tmp, _path, overwrite: true);
            InvalidateCache();
            return true;
        }
        catch
        {
            lock (_cacheGate) _cached = null;
            return false;
        }
    }

    /// <summary>写入后必须丢缓存：同 mtime 分辨率下长度可能不变，靠 mtime 判断会读到旧内容。</summary>
    private void InvalidateCache()
    {
        lock (_cacheGate)
        {
            _cached = null;
            _cachedLength = -1;
        }
    }
}
