using ClassExland.Features.Update;
using System.Text.Json;

namespace ClassExland.Updater;

public sealed class PluginUpdateState
{
    public string CurrentVersion { get; set; } = "";
    public string? LatestVersion { get; set; }
    public string? Sha256 { get; set; }
    public PluginUpdateStage Stage { get; set; } = PluginUpdateStage.Idle;
    public DateTimeOffset UpdatedAt { get; set; }
    public string? LastError { get; set; }
    public string? InstalledPathDigest { get; set; }
    public string? StagedPathDigest { get; set; }
    public string? BackupPathDigest { get; set; }
    public bool NotificationPending { get; set; }
    /// <summary>上次成功向服务器查询更新的时间（UTC），用于跨重启的自动检查节流。</summary>
    public DateTimeOffset? LastCheckedAt { get; set; }

    /// <summary>浅拷贝：字段全是值类型或不可变字符串，落盘快照与内存状态因此互不影响。</summary>
    public PluginUpdateState Clone() => new()
    {
        CurrentVersion = CurrentVersion,
        LatestVersion = LatestVersion,
        Sha256 = Sha256,
        Stage = Stage,
        UpdatedAt = UpdatedAt,
        LastError = LastError,
        InstalledPathDigest = InstalledPathDigest,
        StagedPathDigest = StagedPathDigest,
        BackupPathDigest = BackupPathDigest,
        NotificationPending = NotificationPending,
        LastCheckedAt = LastCheckedAt
    };
}

public sealed class PluginUpdateStateStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;

    public PluginUpdateStateStore(string statePath) => _path = statePath;

    public string StatePath => _path;

    public PluginUpdateState Load()
    {
        try
        {
            if (!File.Exists(_path)) return new PluginUpdateState();
            return JsonSerializer.Deserialize<PluginUpdateState>(File.ReadAllText(_path), Options) ?? new PluginUpdateState();
        }
        catch
        {
            return new PluginUpdateState();
        }
    }

    public PluginUpdateState Save(PluginUpdateState state)
    {
        state.UpdatedAt = DateTimeOffset.UtcNow;
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state, Options));
            File.Move(temp, _path, true);
            return state;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
