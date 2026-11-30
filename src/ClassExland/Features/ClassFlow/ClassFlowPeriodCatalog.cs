using System.Text.Json;

namespace ClassExland.Features.ClassFlow;

/// <summary>某一节上课段的可读标识，供设置页下拉选择，避免“第几节”数错。</summary>
public sealed record PeriodOption(int Index, string Label, string Start, string End)
{
    public override string ToString() => Label;
}

/// <summary>
/// 从档案文件里读出每个星期对应的上课段（含起止时间），用于连堂/晚辅导的可视化选择。
/// 直接读 data/Profiles 下的 JSON：宿主的档案服务在 SDK 2.0 里没有公开 Profile 模型。
/// </summary>
public sealed class ClassFlowPeriodCatalog
{
    private readonly string _profilePath;
    private readonly Dictionary<int, List<PeriodOption>> _cache = new();

    public ClassFlowPeriodCatalog(string profilePath) => _profilePath = profilePath;

    public string ProfilePath => _profilePath;

    public IReadOnlyList<PeriodOption> ForWeekday(int weekday)
    {
        if (_cache.TryGetValue(weekday, out var cached)) return cached;
        var list = Build(weekday);
        _cache[weekday] = list;
        return list;
    }

    /// <summary>该星期所有上课段（按时间排序，Index 从 1 开始，只数上课段）。</summary>
    private List<PeriodOption> Build(int weekday)
    {
        var result = new List<PeriodOption>();
        try
        {
            if (!File.Exists(_profilePath)) return result;
            using var document = JsonDocument.Parse(File.ReadAllText(_profilePath));
            var root = document.RootElement;
            if (!root.TryGetProperty("ClassPlans", out var plans)) return result;
            if (!root.TryGetProperty("TimeLayouts", out var layouts)) return result;

            // 同一天可能有多个课表（不同课表群）；任取一份可用的，节次与时间是一致的。
            foreach (var plan in plans.EnumerateObject())
            {
                if (!plan.Value.TryGetProperty("TimeRule", out var rule)) continue;
                if (!rule.TryGetProperty("WeekDay", out var day) || day.GetInt32() != weekday) continue;
                if (plan.Value.TryGetProperty("IsEnabled", out var enabled) && !enabled.GetBoolean()) continue;
                if (!plan.Value.TryGetProperty("TimeLayoutId", out var layoutId)) continue;
                var id = layoutId.GetString();
                if (string.IsNullOrEmpty(id) || !layouts.TryGetProperty(id, out var layout)) continue;
                if (!layout.TryGetProperty("Layouts", out var slots)) continue;

                var index = 0;
                foreach (var slot in slots.EnumerateArray())
                {
                    if (!slot.TryGetProperty("TimeType", out var type) || type.GetInt32() != 0) continue;
                    index++;
                    var start = Format(slot, "StartTime");
                    var end = Format(slot, "EndTime");
                    result.Add(new PeriodOption(index, $"第 {index} 节　{start}–{end}", start, end));
                }
                if (result.Count > 0) break;
            }
        }
        catch
        {
            // 读档案失败时返回空列表，设置页会退回手动输入节次，不让页面崩。
        }
        return result;
    }

    private static string Format(JsonElement slot, string name)
    {
        if (!slot.TryGetProperty(name, out var value)) return "--:--";
        var text = value.GetString() ?? "";
        // 宿主写的是 "10:30:00"，界面只显示到分钟。
        return text.Length >= 5 ? text[..5] : text;
    }
}
