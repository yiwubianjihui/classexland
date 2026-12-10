using ClassExland.Updater;

namespace ClassExland.Features.Update;

public sealed record PluginUpdateStatus
{
    public PluginUpdateStage Stage { get; init; }
    public string CurrentVersion { get; init; } = "";
    public string? LatestVersion { get; init; }
    public string? Sha256 { get; init; }
    public string? LastError { get; init; }
    public bool RestartPending => Stage is PluginUpdateStage.Staged or PluginUpdateStage.RestartPending or PluginUpdateStage.Applying;
    public bool Staged => Stage is PluginUpdateStage.Staged or PluginUpdateStage.RestartPending;
    public bool UpdateAvailable
    {
        get
        {
            try { return LatestVersion is { } latest && CurrentVersion is { } current && UpdateProtocol.CompareVersions(latest, current) != 0; }
            catch { return false; }
        }
    }
    public DateTimeOffset? UpdatedAt { get; init; }
    /// <summary>上次向服务器查询更新的时间；自动检查按此节流。</summary>
    public DateTimeOffset? LastCheckedAt { get; init; }
    public string? InstalledPathDigest { get; init; }
    public string? StagedPathDigest { get; init; }
    public string? BackupPathDigest { get; init; }
    public bool NotificationPending { get; init; }
    /// <summary>发现新版本后是否在安全窗口自动应用并重启。</summary>
    public bool AutoApply { get; init; }
    /// <summary>是否允许后台自动检查。</summary>
    public bool AutoCheck { get; init; }
    public string StatusText => Stage switch
    {
        PluginUpdateStage.Idle => "空闲",
        PluginUpdateStage.Checking => "检查中",
        PluginUpdateStage.Available => "发现新版本",
        PluginUpdateStage.Downloading => "下载中",
        PluginUpdateStage.Staged => "已下载暂存，待应用",
        PluginUpdateStage.RestartPending => "待应用（不会自动重启）",
        PluginUpdateStage.Applying => "应用中",
        PluginUpdateStage.Succeeded => "更新成功",
        PluginUpdateStage.Failed => "更新失败",
        PluginUpdateStage.Disabled => "自动更新已停用",
        _ => "未知"
    };
}

public sealed record PluginUpdateCheckResult
{
    public bool Ok { get; init; }
    public bool UpdateAvailable { get; init; }
    public string CurrentVersion { get; init; } = "";
    public string? LatestVersion { get; init; }
    public string Message { get; init; } = "";
    public PluginUpdateManifest? Manifest { get; init; }
}

public sealed record PluginUpdateResult
{
    public bool Ok { get; init; }
    public bool Deferred { get; init; }
    public PluginUpdateStage Stage { get; init; }
    public string Message { get; init; } = "";
    public string CurrentVersion { get; init; } = "";
    public string? Version { get; init; }
    public string? LatestVersion => Version;
    public bool UpdateAvailable
    {
        get
        {
            try { return Version is { } version && CurrentVersion is { } current && UpdateProtocol.CompareVersions(version, current) != 0; }
            catch { return false; }
        }
    }
    public bool RestartPending => Stage is PluginUpdateStage.RestartPending or PluginUpdateStage.Applying;
    public static PluginUpdateResult Fail(PluginUpdateStage stage, string message) => new() { Stage = stage, Message = message };
}

public interface IPluginUpdateService
{
    PluginUpdateStatus Status { get; }
    Task<PluginUpdateCheckResult> CheckAsync(CancellationToken ct = default);
    /// <summary>apply=false 仅检查；apply=true 下载、校验并暂存，restartNow=false 时绝不应用或重启宿主。</summary>
    Task<PluginUpdateResult> UpdateAsync(bool apply, bool restartNow, CancellationToken ct = default);
    Task<PluginUpdateResult> ApplyStagedAsync(bool restartNow, CancellationToken ct = default);
}
