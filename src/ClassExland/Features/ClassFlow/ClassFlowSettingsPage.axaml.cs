using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ClassExland.Contracts;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;

namespace ClassExland.Features.ClassFlow;

/// <summary>
/// 连堂与晚辅导的设置页。课节用下拉选「第 N 节 HH:mm–HH:mm」，
/// 不再让用户自己数第几节——周二那两节数学是第 5、6 节，数错就会连错课。
/// </summary>
[SettingsPageInfo("yibianhui.classexland.flow", "连堂 / 晚辅导", "\uE823", "\uE823")]
public partial class ClassFlowSettingsPage : SettingsPageBase
{
    private static readonly string[] Weekdays = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
    private readonly ClassFlowSettingsStore _store;
    private readonly ClassFlowPeriodCatalog _catalog;

    public ClassFlowSettingsPage(ClassFlowSettingsStore store, IPluginPaths paths)
    {
        _store = store;
        _catalog = new ClassFlowPeriodCatalog(ResolveProfilePath(paths));
        InitializeComponent();
        Reload();
    }

    public ObservableCollection<FlowRow> Links { get; } = new();
    public ObservableCollection<FlowRow> Tutors { get; } = new();

    /// <summary>从插件配置目录反推 data 目录，再找 Profiles 下当前档案。</summary>
    private static string ResolveProfilePath(IPluginPaths paths)
    {
        try
        {
            var data = Path.GetFullPath(Path.Combine(paths.ConfigDirectory, "..", "..", ".."));
            var profiles = Path.Combine(data, "Profiles");
            if (!Directory.Exists(profiles)) return Path.Combine(profiles, "YBH.json");
            var current = Directory.GetFiles(profiles, "*.json")
                .Where(f => !Path.GetFileName(f).Contains(".bak", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f) == "YBH.json" ? 0 : 1)
                .ThenBy(f => f)
                .FirstOrDefault();
            return current ?? Path.Combine(profiles, "YBH.json");
        }
        catch
        {
            return "";
        }
    }

    private void Reload()
    {
        var settings = _store.Load();
        FlowEnabledBox.IsChecked = settings.Enabled;
        ConsecutiveEnabledBox.IsChecked = settings.ConsecutiveEnabled;
        TutoringEnabledBox.IsChecked = settings.TutoringEnabled;
        SuppressDutyBox.IsChecked = settings.SuppressDutyReminder;
        ConsecutiveTextBox.Text = settings.ConsecutiveText;
        TutoringTextBox.Text = settings.TutoringText;
        SecondsBox.Value = settings.NoticeSeconds;
        ConsecutiveMaskTextBox.Text = settings.ConsecutiveMaskText;
        TutoringMaskTextBox.Text = settings.TutoringMaskText;
        MaskSecondsBox.Value = settings.MaskSeconds;

        Links.Clear();
        foreach (var link in settings.ConsecutiveLinks.OrderBy(l => l.Weekday).ThenBy(l => l.ClassIndex))
            Links.Add(NewRow(link.Weekday, link.ClassIndex));
        Tutors.Clear();
        foreach (var block in settings.TutoringBlocks.OrderBy(b => b.Weekday).ThenBy(b => b.ClassIndex))
            Tutors.Add(NewRow(block.Weekday, block.ClassIndex, block.SplitTime));

        LinkItems.ItemsSource = Links;
        TutorItems.ItemsSource = Tutors;
        PathText.Text = $"配置文件：{_store.Path}；课表：{_catalog.ProfilePath}";
        StatusText.Text = _catalog.ForWeekday(2).Count == 0
            ? "没读到课表，课节下拉会是空的；请确认档案文件存在。"
            : "已载入";
    }

    private FlowRow NewRow(int weekday, int classIndex, string splitTime = "")
    {
        var row = new FlowRow { Weekday = Math.Clamp(weekday, 0, 6), SplitTime = splitTime };
        row.SetOptions(_catalog.ForWeekday(row.Weekday));
        row.Selected = row.Options.FirstOrDefault(o => o.Index == classIndex) ?? row.Options.FirstOrDefault();
        return row;
    }

    private void Weekday_OnChanged(object? sender, SelectionChangedEventArgs e)
    {
        if ((sender as ComboBox)?.DataContext is not FlowRow row) return;
        var previous = row.Selected?.Index ?? 1;
        row.SetOptions(_catalog.ForWeekday(row.Weekday));
        row.Selected = row.Options.FirstOrDefault(o => o.Index == previous) ?? row.Options.FirstOrDefault();
    }

    private void AddLink_OnClick(object? sender, RoutedEventArgs e) => Links.Add(NewRow(2, 5));

    private void RemoveLink_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is FlowRow row) Links.Remove(row);
    }

    private void AddTutor_OnClick(object? sender, RoutedEventArgs e) => Tutors.Add(NewRow(1, 12, "19:00"));

    private void RemoveTutor_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is FlowRow row) Tutors.Remove(row);
    }

    private void Reload_OnClick(object? sender, RoutedEventArgs e) => Reload();

    private void Save_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var missing = Links.Concat(Tutors).FirstOrDefault(r => r.Selected is null);
            if (missing is not null)
            {
                StatusText.Text = "有未选课节的条目，请先选择具体课节（或删掉该行）。";
                return;
            }
            var badTime = Tutors.FirstOrDefault(t => !IsValidSplit(t));
            if (badTime is not null)
            {
                StatusText.Text = $"分段时刻不合法：{badTime.SplitTime}（要 HH:mm，且要落在该节课内）。";
                return;
            }
            var settings = new ClassFlowSettings
            {
                Enabled = FlowEnabledBox.IsChecked == true,
                ConsecutiveEnabled = ConsecutiveEnabledBox.IsChecked == true,
                ConsecutiveText = ConsecutiveTextBox.Text ?? "",
                TutoringEnabled = TutoringEnabledBox.IsChecked == true,
                TutoringText = TutoringTextBox.Text ?? "",
                NoticeSeconds = (int)(SecondsBox.Value ?? 8),
                ConsecutiveMaskText = ConsecutiveMaskTextBox.Text ?? "",
                TutoringMaskText = TutoringMaskTextBox.Text ?? "",
                MaskSeconds = (int)(MaskSecondsBox.Value ?? 3),
                SuppressDutyReminder = SuppressDutyBox.IsChecked == true,
                ConsecutiveLinks = Links.Select(r => new ConsecutiveClassLink
                {
                    Weekday = r.Weekday,
                    ClassIndex = r.Selected!.Index
                }).ToList(),
                TutoringBlocks = Tutors.Select(r => new TutoringBlock
                {
                    Weekday = r.Weekday,
                    ClassIndex = r.Selected!.Index,
                    SplitTime = (r.SplitTime ?? "").Trim()
                }).ToList()
            };
            _store.Save(settings);
            StatusText.Text = $"已保存：连堂 {settings.ConsecutiveLinks.Count} 条、晚辅导 {settings.TutoringBlocks.Count} 条；时间线会在下一分钟内重算。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "保存失败：" + ex.Message;
        }
    }

    private static bool IsValidSplit(FlowRow row)
    {
        if (row.Selected is null) return false;
        if (!ClassFlowSettings.TryParseTime(row.SplitTime, out var split)) return false;
        if (!ClassFlowSettings.TryParseTime(row.Selected.Start, out var start)) return true;
        if (!ClassFlowSettings.TryParseTime(row.Selected.End, out var end)) return true;
        return split > start && split < end;
    }

    /// <summary>一行规则：星期 + 选中的课节（连堂时表示“与下一节连上”）。</summary>
    public sealed class FlowRow : INotifyPropertyChanged
    {
        private PeriodOption? _selected;

        public string[] WeekdayOptions { get; } = Weekdays;

        public int Weekday { get; set; }

        public ObservableCollection<PeriodOption> Options { get; } = new();

        public string SplitTime { get; set; } = "";

        public PeriodOption? Selected
        {
            get => _selected;
            set
            {
                if (ReferenceEquals(_selected, value)) return;
                _selected = value;
                Raise();
            }
        }

        public string Preview => Selected is null
            ? "（未选择课节）"
            : $"{Weekdays[Weekday]} {Selected.Label}";

        public void SetOptions(IReadOnlyList<PeriodOption> options)
        {
            Options.Clear();
            foreach (var option in options) Options.Add(option);
            Raise(nameof(Preview));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Raise([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
