using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Attributes;
using ClassIsland.Shared;
using ClassExland.Contracts;
using ClassExland.Features.Duty.Models;
using ClassExland.Features.Duty.Services;

namespace ClassExland.Features.Duty.Controls;

/// <summary>
/// 主界面值日组件：严格单行“[时段] 项目：姓名 · 项目：姓名”，超长省略；
/// 无人时整块隐藏（并通过规则集把整行也隐藏）；编辑模式强制可见。
/// </summary>
[ComponentInfo("B4E8A1C7-6D23-4F90-A5B1-3C7D9E2F4A08", "值日表", "\uE823",
    "单行显示当前时段的值日名单，课间与上课均可用。")]
public partial class DutyComponent : ComponentBase<DutyComponentSettings>
{
    private readonly DutyService _dutyService;
    private readonly IBellTimeline _bell;
    private readonly ILessonsService _lessonsService;
    private readonly IComponentsService _componentsService;

    private bool _settingsHooked;
    private bool _dutySettingsHooked;
    private bool _eventsHooked;

    public DutyComponent(DutyService dutyService, IBellTimeline bell,
        ILessonsService lessonsService, IComponentsService componentsService)
    {
        _dutyService = dutyService;
        _bell = bell;
        _lessonsService = lessonsService;
        _componentsService = componentsService;
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookEvents();
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UnhookEvents();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnBellMomentReached(object? sender, BellMoment e) => RefreshOnUiThread();

    private void OnPostMainTimerTicked(object? sender, EventArgs e) => RefreshOnUiThread();

    private void OnLessonsStateChanged(object? sender, EventArgs e) => RefreshOnUiThread();

    private void OnComponentSettingsChanged(object? sender,
        System.ComponentModel.PropertyChangedEventArgs e) => RefreshOnUiThread();

    private void OnDutySettingsChanged(object? sender,
        System.ComponentModel.PropertyChangedEventArgs e) => RefreshOnUiThread();

    /// <summary>
    /// 订阅只发生在 attach，退订发生在 detach。宿主切布局时不会销毁组件实例，
    /// 构造期订阅又从不退订会让旧实例每秒被唤醒一次（多次换布局后主界面每秒收到几十次刷新）。
    /// </summary>
    private void HookEvents()
    {
        try
        {
            if (!_eventsHooked)
            {
                _bell.MomentReached += OnBellMomentReached;
                _lessonsService.PostMainTimerTicked += OnPostMainTimerTicked;
                _lessonsService.CurrentTimeStateChanged += OnLessonsStateChanged;
                _eventsHooked = true;
            }
        }
        catch
        {
            // 事件订阅失败不应导致插件被禁用。
        }
        HookSettings();
    }

    private void UnhookEvents()
    {
        try
        {
            if (_eventsHooked)
            {
                _bell.MomentReached -= OnBellMomentReached;
                _lessonsService.PostMainTimerTicked -= OnPostMainTimerTicked;
                _lessonsService.CurrentTimeStateChanged -= OnLessonsStateChanged;
                _eventsHooked = false;
            }
        }
        catch
        {
            // 退订失败只影响本实例。
        }
        UnhookSettings();
    }

    private void HookSettings()
    {
        if (!_settingsHooked && Settings != null)
        {
            Settings.PropertyChanged += OnComponentSettingsChanged;
            _settingsHooked = true;
        }
        if (!_dutySettingsHooked)
        {
            _dutyService.Settings.PropertyChanged += OnDutySettingsChanged;
            _dutySettingsHooked = true;
        }
    }

    private void UnhookSettings()
    {
        if (_settingsHooked && Settings != null)
        {
            Settings.PropertyChanged -= OnComponentSettingsChanged;
            _settingsHooked = false;
        }
        if (_dutySettingsHooked)
        {
            _dutyService.Settings.PropertyChanged -= OnDutySettingsChanged;
            _dutySettingsHooked = false;
        }
    }

    private void RefreshOnUiThread() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        try
        {
            if (_eventsHooked) HookSettings();
            if (Settings == null) return;

            var view = _dutyService.CurrentAt(DateTimeOffset.Now);
            var parts = view?.Items.Take(Math.Max(1, Settings.MaxItems)).Select(item =>
            {
                var names = item.Persons.Count == 0 ? "—" : string.Join("、", item.Persons.Select(p => p.Name));
                return $"{item.Project}：{names}";
            }) ?? Enumerable.Empty<string>();
            var text = string.Join(" · ", parts);
            if (view != null && view.Items.Count > Settings.MaxItems) text += " …";

            // 「无人」不只等于没有时段：时段存在但人员全为空/空白时也要整块隐藏。
            // 整行隐藏的规则集状态由 DutyRulesetMonitor 维护，组件只负责自己的可见性。
            var hasPeople = DutyRulesetMonitor.EvaluateHasPeople(view);
            var isEmpty = !hasPeople || string.IsNullOrWhiteSpace(text);
            TitleText.Text = Settings.Title;
            BadgeText.Text = view == null ? "" : $"[{view.SlotLabel}]";
            BadgeText.IsVisible = !isEmpty && _dutyService.Settings.ShowSlotBadge;
            // 没有值日安排时不再显示「暂无安排」和一个孤零零的分隔点：
            // 没内容就整行不收，避免第二段留白（20 班关掉值日后就是这个样子）。
            ItemsText.Text = isEmpty ? "" : text;
            ItemsText.IsVisible = !isEmpty;
            ItemsText.Opacity = 0.85;
            SeparatorText.IsVisible = !isEmpty && !string.IsNullOrWhiteSpace(Settings.Title);

            var visible = DutyFeaturePolicy.IsComponentVisible(
                _dutyService.Settings,
                Settings,
                _lessonsService.CurrentState,
                _componentsService.IsManagementMode)
                && DutyFeaturePolicy.ShouldRenderComponent(!isEmpty, _componentsService.IsManagementMode);

            RootCard.IsVisible = visible;
        }
        catch
        {
            // 刷新异常不应导致插件被禁用；保持上一次渲染结果。
        }
    }
}
