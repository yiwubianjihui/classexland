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
    private readonly DutyRulesetState _rulesetState;

    private bool _settingsHooked;
    private bool _dutySettingsHooked;

    public DutyComponent(DutyService dutyService, IBellTimeline bell,
        ILessonsService lessonsService, IComponentsService componentsService,
        DutyRulesetState rulesetState)
    {
        _dutyService = dutyService;
        _bell = bell;
        _lessonsService = lessonsService;
        _componentsService = componentsService;
        _rulesetState = rulesetState;
        InitializeComponent();

        try
        {
            _bell.MomentReached += OnBellMomentReached;
            _lessonsService.PostMainTimerTicked += OnPostMainTimerTicked;
            _lessonsService.CurrentTimeStateChanged += OnLessonsStateChanged;
        }
        catch
        {
            // 事件订阅失败不应导致插件被禁用。
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookSettings();
        Refresh();
    }

    private void OnBellMomentReached(object? sender, BellMoment e) => RefreshOnUiThread();

    private void OnPostMainTimerTicked(object? sender, EventArgs e) => RefreshOnUiThread();

    private void OnLessonsStateChanged(object? sender, EventArgs e) => RefreshOnUiThread();

    private void HookSettings()
    {
        if (_settingsHooked || Settings == null) return;
        Settings.PropertyChanged += (_, _) => RefreshOnUiThread();
        _settingsHooked = true;

        if (!_dutySettingsHooked)
        {
            _dutyService.Settings.PropertyChanged += (_, _) => RefreshOnUiThread();
            _dutySettingsHooked = true;
        }
    }

    private void RefreshOnUiThread() => Dispatcher.UIThread.Post(Refresh);

    private static void NotifyRulesetChanged()
    {
        try { IAppHost.TryGetService<IRulesetService>()?.NotifyStatusChanged(); }
        catch { /* 规则服务不可用时只影响整行隐藏，组件自身仍正确隐藏。 */ }
    }

    private void Refresh()
    {
        try
        {
            HookSettings();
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
            var hasPeople = view?.Items.Any(item =>
                item.Persons.Any(person => !string.IsNullOrWhiteSpace(person.Name))) == true;
            var isEmpty = !hasPeople || string.IsNullOrWhiteSpace(text);
            if (_rulesetState.Update(hasPeople)) NotifyRulesetChanged();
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
