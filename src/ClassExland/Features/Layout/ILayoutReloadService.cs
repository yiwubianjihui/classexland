namespace ClassExland.Features.Layout;

/// <summary>
/// 配置写入后的安全热重载入口。Remote / Bridge 只依赖此窄接口，不与 Layout 内部实现耦合。
/// </summary>
public interface ILayoutReloadService
{
    Task ReloadAndReapplyAsync(CancellationToken ct = default);
}
