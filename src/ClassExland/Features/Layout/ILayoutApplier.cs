namespace ClassExland.Features.Layout;

public enum LayoutTargetKind
{
    Class,
    Break
}

public sealed record LayoutApplyResult(bool Ok, string Message);

/// <summary>已解析的显式命名目标，不依赖反射或 target 约定字符串。</summary>
public sealed record LayoutApplyRequest(string Key, string ComponentConfig, double Scale, double Opacity);

/// <summary>
/// 把布局配置应用到宿主。实现只做内存态设置或调用宿主服务，绝不覆盖 Automations/Default.json。
/// </summary>
public interface ILayoutApplier
{
    Task<LayoutApplyResult> ApplyAsync(LayoutTargetKind target, LayoutConfig config, CancellationToken ct = default);

    /// <summary>应用显式目标；旧实现可通过默认接口方法继续兼容内置 class/break。</summary>
    Task<LayoutApplyResult> ApplyAsync(LayoutApplyRequest request, CancellationToken ct = default)
        => ApplyAsync(request.Key.Equals("class", StringComparison.OrdinalIgnoreCase)
            ? LayoutTargetKind.Class
            : LayoutTargetKind.Break, new LayoutConfig
            {
                ClassComponentConfig = request.ComponentConfig,
                ClassScale = request.Scale,
                ClassOpacity = request.Opacity,
                BreakComponentConfig = request.ComponentConfig,
                BreakScale = request.Scale,
                BreakOpacity = request.Opacity
            }, ct);

    /// <summary>列出宿主现有的组件配置名（用于设置页下拉框）；读不到时返回空列表。</summary>
    IReadOnlyList<string> GetComponentConfigNames();
}
