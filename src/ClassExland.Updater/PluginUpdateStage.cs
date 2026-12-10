namespace ClassExland.Features.Update;

// 状态契约由插件与独立 Updater 共用；程序集仍保持独立，不依赖 ClassIsland SDK。
public enum PluginUpdateStage
{
    Idle,
    Checking,
    Available,
    Downloading,
    Staged,
    RestartPending,
    Applying,
    Succeeded,
    Failed,
    Disabled
}
