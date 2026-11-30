using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;

namespace ClassExland.Features.ClassFlow;

/// <summary>连堂与晚辅导的设置页：按“星期 + 第几节”勾选，写回 class-flow.json。</summary>
[SettingsPageInfo("yibianhui.classexland.flow", "连堂 / 晚辅导", "\uE823", "\uE823")]
public partial class ClassFlowSettingsPage : SettingsPageBase
{
    private static readonly string[] Weekdays = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
    private readonly ClassFlowSettingsStore _store;

    public ClassFlowSettingsPage(ClassFlowSettingsStore store)
    {
        _store = store;
        InitializeComponent();
        Reload();
    }

    public ObservableCollection<LinkRow> Links { get; } = new();
    public ObservableCollection<TutorRow> Tutors { get; } = new();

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
        Links.Clear();
        foreach (var link in settings.ConsecutiveLinks.OrderBy(l => l.Weekday).ThenBy(l => l.ClassIndex))
            Links.Add(new LinkRow { Weekday = Math.Clamp(link.Weekday, 0, 6), ClassIndex = link.ClassIndex });
        Tutors.Clear();
        foreach (var block in settings.TutoringBlocks.OrderBy(b => b.Weekday).ThenBy(b => b.ClassIndex))
            Tutors.Add(new TutorRow { Weekday = Math.Clamp(block.Weekday, 0, 6), ClassIndex = block.ClassIndex, SplitTime = block.SplitTime });
        LinkItems.ItemsSource = Links;
        TutorItems.ItemsSource = Tutors;
        PathText.Text = "配置文件：" + _store.Path;
        StatusText.Text = "已载入";
    }

    private void AddLink_OnClick(object? sender, RoutedEventArgs e)
        => Links.Add(new LinkRow { Weekday = 2, ClassIndex = 1 });

    private void RemoveLink_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is LinkRow row) Links.Remove(row);
    }

    private void AddTutor_OnClick(object? sender, RoutedEventArgs e)
        => Tutors.Add(new TutorRow { Weekday = 1, ClassIndex = 1, SplitTime = "19:00" });

    private void RemoveTutor_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is TutorRow row) Tutors.Remove(row);
    }

    private void Reload_OnClick(object? sender, RoutedEventArgs e) => Reload();

    private void Save_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var bad = Tutors.FirstOrDefault(t => !ClassFlowSettings.TryParseTime(t.SplitTime, out _)
                                                 || !IsInside(t.SplitTime));
            if (bad is not null)
            {
                StatusText.Text = $"分段时刻格式不对：{bad.SplitTime}（用 HH:mm）";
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
                SuppressDutyReminder = SuppressDutyBox.IsChecked == true,
                ConsecutiveLinks = Links
                    .Select(l => new ConsecutiveClassLink { Weekday = l.Weekday, ClassIndex = l.ClassIndex })
                    .Where(l => l.ClassIndex >= 1)
                    .ToList(),
                TutoringBlocks = Tutors
                    .Select(t => new TutoringBlock { Weekday = t.Weekday, ClassIndex = t.ClassIndex, SplitTime = (t.SplitTime ?? "").Trim() })
                    .Where(t => t.ClassIndex >= 1)
                    .ToList()
            };
            _store.Save(settings);
            StatusText.Text = $"已保存：{settings.ConsecutiveLinks.Count} 条连堂、{settings.TutoringBlocks.Count} 条晚辅导；铃声时间线会在下一分钟内重算。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "保存失败：" + ex.Message;
        }
    }

    private static bool IsInside(string? text)
        => ClassFlowSettings.TryParseTime(text, out var value) && value >= TimeSpan.Zero && value < TimeSpan.FromDays(1);

    public sealed class LinkRow
    {
        public string[] WeekdayOptions { get; } = Weekdays;
        public int Weekday { get; set; }
        public int ClassIndex { get; set; }
    }

    public sealed class TutorRow
    {
        public string[] WeekdayOptions { get; } = Weekdays;
        public int Weekday { get; set; }
        public int ClassIndex { get; set; }
        public string SplitTime { get; set; } = "";
    }
}
