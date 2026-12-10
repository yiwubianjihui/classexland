using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassExland.Features.Remote;

public static class RemoteJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    internal static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

/// <summary>
/// 服务器返回的清单。body 原文用于 HMAC 校验；Version/ETag 用于避免重复应用。
/// </summary>
public sealed class RemoteManifest
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("etag")]
    public string ETag { get; set; } = "";

    /// <summary>服务端当前快照的内容哈希（tree hash），上传时作为 base 做冲突检测。</summary>
    [JsonPropertyName("head")]
    public string Head { get; set; } = "";

    /// <summary>服务端上传端点路径（老版本服务端没有该字段，客户端自行推导）。</summary>
    [JsonPropertyName("uploadPath")]
    public string UploadPath { get; set; } = "";

    [JsonPropertyName("snapshot")]
    public RemoteSnapshot? Snapshot { get; set; }

    [JsonPropertyName("commands")]
    public List<RemoteCommand> Commands { get; set; } = new();

    /// <summary>可选：对响应原文做 HMAC-SHA256 后的十六进制串。</summary>
    [JsonPropertyName("signature")]
    public string Signature { get; set; } = "";
}

/// <summary>完整配置快照：插件配置文件 + ClassIsland 核心配置。</summary>
public sealed class RemoteSnapshot
{
    /// <summary>键为插件配置文件名（如 layout.json / duty.json），值为完整 JSON 内容。</summary>
    [JsonPropertyName("pluginConfigs")]
    public Dictionary<string, JsonElement> PluginConfigs { get; set; } = new();

    [JsonPropertyName("core")]
    public CoreConfigSnapshot? Core { get; set; }
}

public sealed class CoreConfigSnapshot
{
    /// <summary>Settings.json 的新内容。</summary>
    [JsonPropertyName("settingsJson")]
    public JsonElement SettingsJson { get; set; }

    /// <summary>Settings.json 在生成快照时的哈希（用于冲突检测）；为空表示不校验。</summary>
    [JsonPropertyName("settingsBaseHash")]
    public string SettingsBaseHash { get; set; } = "";

    /// <summary>键为档案文件名（如 YBH.json），值为新内容与生成时哈希。</summary>
    [JsonPropertyName("profiles")]
    public Dictionary<string, CoreProfileEntry> Profiles { get; set; } = new();

    /// <summary>键为组件布局文件名（Default.json / offclass.json），结构与 profiles 相同。</summary>
    [JsonPropertyName("layouts")]
    public Dictionary<string, CoreProfileEntry> Layouts { get; set; } = new();
}

public sealed class CoreProfileEntry
{
    [JsonPropertyName("json")]
    public JsonElement Json { get; set; }

    [JsonPropertyName("baseHash")]
    public string BaseHash { get; set; } = "";
}

/// <summary>远程指令：映射到 ICommandDispatcher 的 CommandRequest，与 CLI 共用命令层。</summary>
public sealed class RemoteCommand
{
    /// <summary>服务端给的稳定 id，客户端按它去重。</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("command")]
    public string Command { get; set; } = "";

    [JsonPropertyName("args")]
    public Dictionary<string, string?> Args { get; set; } = new();

    [JsonPropertyName("apply")]
    public bool Apply { get; set; } = true;

    [JsonPropertyName("dryRun")]
    public bool DryRun { get; set; } = false;
}

/// <summary>指令执行结果，随 ack 一起回传；服务端存进最近结果并在管理页展示。</summary>
public sealed class RemoteCommandOutcome
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("command")]
    public string Command { get; set; } = "";

    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    /// <summary>命令返回的结构化数据（已脱敏、服务端会限制大小），管理页可展开查看。</summary>
    [JsonPropertyName("data")]
    public JsonElement? Data { get; set; }

    [JsonPropertyName("at")]
    public string At { get; set; } = "";
}

public sealed class SyncReport
{
    public bool Ok { get; set; }
    public string Version { get; set; } = "";
    public string ETag { get; set; } = "";
    public string Head { get; set; } = "";
    public bool NeedApply { get; set; }
    public bool LocalDirty { get; set; }
    public List<string> Notes { get; } = new();
    public List<string> RolledBack { get; } = new();
    public int FailedCommandCount { get; set; }
    /// <summary>本次通过 JSON 三方合并写入的文件数。</summary>
    public int MergedFiles { get; set; }
    /// <summary>本次存在冲突、保留本地的文件数。</summary>
    public int ConflictFiles { get; set; }
    public string Operation { get; set; } = "";

    public void Add(string note) => Notes.Add(note);
}

/// <summary>本地配置上传结果。</summary>
public sealed class UploadResult
{
    public bool Ok { get; set; }
    /// <summary>服务端确认冲突、上传内容进入待审队列。</summary>
    public bool Conflict { get; set; }
    /// <summary>服务端处于 review 模式：内容已收下，等管理页发布后才成为正式版本。</summary>
    public bool Pending { get; set; }
    /// <summary>待审记录 id，管理页可据此定位。</summary>
    public string PendingId { get; set; } = "";
    public string Head { get; set; } = "";
    public string Version { get; set; } = "";
    public DateTimeOffset? UploadedAt { get; set; }
    public string Message { get; set; } = "";
    public IReadOnlyList<string> Files { get; set; } = Array.Empty<string>();
}

public sealed class ApplyFileResult
{
    public bool Ok { get; set; }
    public string Path { get; set; } = "";
    public string? BackupPath { get; set; }
    public string Message { get; set; } = "";
    public bool ConflictKeptLocal { get; set; }
}

public enum SyncState
{
    Disabled,
    Idle,
    Syncing,
    UpToDate,
    UpdateAvailable,
    Failed,
    Uploaded,
    /// <summary>本机内容已提交云端待审，发布前不再重复上传/通知。</summary>
    Pending
}

/// <summary>所有 remote.status / CLI / loopback 共用的公开状态，绝不包含凭据或配置原文。</summary>
public sealed class RemotePublicStatus
{
    public bool Enabled { get; set; }
    public bool DisabledByMarker { get; set; }
    public bool CanSync { get; set; }
    public SyncState SyncState { get; set; } = SyncState.Disabled;
    public string StatusText { get; set; } = "";
    public string? ConfigurationVersion { get; set; }
    public string? ConfigurationETag { get; set; }
    public string? ConfigurationHead { get; set; }
    public string? ServerVersion { get; set; }
    public string? ServerETag { get; set; }
    public bool UpdateAvailable { get; set; }
    public bool LocalDirty { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }
    public DateTimeOffset? LastSuccessfulUploadAt { get; set; }
    public DateTimeOffset? LastSuccessAt { get; set; }
    public bool? LastOk { get; set; }
    public string? LastMessage { get; set; }
    public string? LastConflict { get; set; }
    public bool Busy { get; set; }
    /// <summary>
    /// remote-state.json 本次读取失败，展示的是上一次成功的快照。
    /// 与「没有状态文件」区分开：后者是真的还没同步过。
    /// </summary>
    public bool StateReadFailed { get; set; }
    public bool CoreSyncEnabled { get; set; }
    public bool SnapshotSyncEnabled { get; set; }
    public bool CommandQueueEnabled { get; set; }
    public bool AutoUpload { get; set; }
    /// <summary>云端优先：服务端有新版本时即使本地有未上报改动也下发。</summary>
    public bool CloudWins { get; set; }
    /// <summary>界面锁定，见 RemoteConfig.LockUi。</summary>
    public bool LockUi { get; set; }
    /// <summary>出站代理策略：off / system / url。</summary>
    public string ProxyMode { get; set; } = "off";
    public int PollIntervalSeconds { get; set; }
    public int CommandPollSeconds { get; set; }
    public int FailedCommandCount { get; set; }

    // 兼容旧设置页字段
    public string LastVersion => ConfigurationVersion ?? "";
    public string LastETag => ConfigurationETag ?? "";
    public string HeadHash => ConfigurationHead ?? "";
    public DateTimeOffset? LastUploadAt => LastSuccessfulUploadAt;
}

public sealed class RemoteVersionEntry
{
    public string Id { get; set; } = "";
    public string? Parent { get; set; }
    public string Version { get; set; } = "";
    public string? Message { get; set; }
    public string? Author { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public IReadOnlyList<string> ChangedFiles { get; set; } = Array.Empty<string>();
    public bool IsHead { get; set; }
}

public sealed class RemoteVersionPage
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string Device { get; set; } = "";
    public string? CurrentVersion { get; set; }
    public string? Head { get; set; }
    public int Offset { get; set; }
    public int Limit { get; set; }
    public int Total { get; set; }
    public IReadOnlyList<RemoteVersionEntry> Items { get; set; } = Array.Empty<RemoteVersionEntry>();
    public IReadOnlyList<RemotePendingUpload> Pending { get; set; } = Array.Empty<RemotePendingUpload>();
}

public sealed class RemotePendingUpload
{
    public string Id { get; set; } = "";
    public string? Message { get; set; }
    public string? CreatedAt { get; set; }
    public IReadOnlyList<string> ChangedFiles { get; set; } = Array.Empty<string>();
}

public sealed class RemoteVersionDiff
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string FromVersion { get; set; } = "";
    public string ToVersion { get; set; } = "";
    public IReadOnlyDictionary<string, string> Changes { get; set; } = new Dictionary<string, string>();
}

public sealed class RemoteRollbackRequest
{
    public string Device { get; set; } = "";
    public string TargetVersion { get; set; } = "";
    public string ExpectedHead { get; set; } = "";
    public bool Confirm { get; set; }
}

public sealed class RemoteRollbackResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string? Version { get; set; }
    public string? CommitId { get; set; }
    public string? Head { get; set; }
}
