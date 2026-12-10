using ClassExland.Contracts;
using ClassExland.Features.Duty.Models;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Duty.Services;

/// <summary>
/// 「当前时段是否有值日人员」的维护者：驱动宿主规则集隐藏整行值日。
///
/// 这件事必须在单例服务里做，不能放在 <c>DutyComponent</c> 里。宿主切换布局时只是把组件
/// 从视觉树摘掉、实例仍被 DI 与事件长期持有；靠组件刷新维护状态会带来两个问题：
/// 1）旧实例仍在被每秒 tick 唤醒并各自写一次全局状态，谁最后写谁生效；
/// 2）值日组件没被放进布局时根本没人维护状态，规则集就会卡在上一条值。
/// 本服务只订阅宿主主计时器与设置变更，不碰任何控件。
/// </summary>
public sealed class DutyRulesetMonitor : IHostedService
{
    private readonly DutyService _duty;
    private readonly DutyRulesetState _state;
    private readonly ILessonsService? _lessons;
    private bool _started;

    public DutyRulesetMonitor(IServiceProvider services, DutyService duty, DutyRulesetState state)
    {
        _duty = duty;
        _state = state;
        _lessons = services.GetService(typeof(ILessonsService)) as ILessonsService;
        try
        {
            duty.Settings.PropertyChanged += OnDutySettingsChanged;
        }
        catch { /* 设置对象不支持通知时只影响即时刷新，主计时器仍会兜底 */ }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_started) return Task.CompletedTask;
        _started = true;
        try
        {
            if (_lessons is not null) _lessons.PostMainTimerTicked += OnMainTimerTicked;
        }
        catch { /* 订阅失败不影响宿主，只是退化为只在设置变化时刷新 */ }
        Refresh();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (!_started) return Task.CompletedTask;
        _started = false;
        try
        {
            if (_lessons is not null) _lessons.PostMainTimerTicked -= OnMainTimerTicked;
        }
        catch { /* 忽略 */ }
        return Task.CompletedTask;
    }

    private void OnMainTimerTicked(object? sender, EventArgs e) => Refresh();

    private void OnDutySettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => Refresh();

    /// <summary>重算状态；返回是否发生变化（调用方据此决定是否通知规则集）。</summary>
    public bool Refresh()
    {
        try
        {
            var hasPeople = EvaluateHasPeople(_duty.CurrentAt(DateTimeOffset.Now));
            if (!_state.Update(hasPeople)) return false;
            NotifyRulesetChanged();
            return true;
        }
        catch
        {
            // 求值异常保持上一条状态，绝不让宿主因为插件异常禁用插件。
            return false;
        }
    }

    /// <summary>
    /// 「无人」不只等于没有时段：时段存在但人员全为空/空白时也算没人。
    /// 纯函数，供单测直接覆盖两班配置的实际形状。
    /// </summary>
    public static bool EvaluateHasPeople(DutyView? view)
        => view?.Items.Any(item => item.Persons.Any(p => !string.IsNullOrWhiteSpace(p.Name))) == true;

    private static void NotifyRulesetChanged()
    {
        try { IAppHost.TryGetService<IRulesetService>()?.NotifyStatusChanged(); }
        catch { /* 规则服务不可用时只影响整行隐藏，组件自身仍正确隐藏。 */ }
    }
}
