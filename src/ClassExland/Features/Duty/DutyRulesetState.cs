namespace ClassExland.Features.Duty;

/// <summary>
/// 当前是否有值日人员。供宿主规则集判断「值日行是否该隐藏」使用：
/// 组件刷新时更新状态并通知规则集重新求值。
/// </summary>
public sealed class DutyRulesetState
{
    public const string RuleId = "yibianhui.duty.hasPerson";

    private volatile bool _hasPeople;

    public DutyRulesetState() => Current = this;

    public static DutyRulesetState? Current { get; private set; }

    public bool HasPeople => _hasPeople;

    /// <summary>状态有变化返回 true，调用方据此通知规则集刷新。</summary>
    public bool Update(bool hasPeople)
    {
        if (_hasPeople == hasPeople) return false;
        _hasPeople = hasPeople;
        return true;
    }
}
