namespace ClassExland.Features.Layout;

/// <summary>
/// 回读的宿主布局与期望目标的纯比较逻辑：组件名按 Ordinal 精确匹配，缩放/透明度容忍浮点误差。
/// 供 LayoutModule 的定期对账与单元测试共用，不读写配置、不触碰宿主。
/// </summary>
public static class LayoutStateMatcher
{
    /// <summary>缩放与透明度的允许误差。</summary>
    public const double Tolerance = 0.001;

    public static bool Matches(LayoutSnapshot? actual, LayoutApplyRequest? expected)
    {
        if (actual is null || expected is null) return false;
        return string.Equals(actual.ComponentConfig, expected.ComponentConfig, StringComparison.Ordinal)
               && Math.Abs(actual.Scale - expected.Scale) <= Tolerance
               && Math.Abs(actual.Opacity - expected.Opacity) <= Tolerance
               && (!expected.WindowDockingLocation.HasValue
                   || actual.WindowDockingLocation == expected.WindowDockingLocation);
    }
}
