namespace ClassExland.Features.Remote;

/// <summary>轻量状态组件的纯展示映射；不依赖 Avalonia 或宿主对象，便于单测。</summary>
public readonly record struct RemoteStatusView(string Icon, string Text);

public static class RemoteStatusText
{
    /// <summary>
    /// 上课课表右侧只保留四种短文字：已同步 / 同步中 / 待审 / 失败。
    /// 停用与空闲也用「已同步」图标语义，避免占用额外宽度。
    /// </summary>
    public static RemoteStatusView Map(SyncState state) => state switch
    {
        SyncState.Syncing => new RemoteStatusView("↻", "同步中"),
        SyncState.UpdateAvailable => new RemoteStatusView("↻", "同步中"),
        SyncState.Pending => new RemoteStatusView("◷", "待审"),
        SyncState.Failed => new RemoteStatusView("!", "失败"),
        SyncState.Uploaded => new RemoteStatusView("✓", "已同步"),
        SyncState.UpToDate => new RemoteStatusView("✓", "已同步"),
        SyncState.Disabled => new RemoteStatusView("–", "已停用"),
        _ => new RemoteStatusView("✓", "已同步")
    };
}
