using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassExland.Features.Update;

/// <summary>插件自动更新开关；落盘为配置目录下的 <c>update-options.json</c>。</summary>
public sealed class UpdateOptions
{
    /// <summary>发现新版本后是否在安全窗口自动应用并重启 ClassIsland。默认开。</summary>
    [JsonPropertyName("AutoApply")]
    public bool AutoApply { get; set; } = true;

    /// <summary>是否允许后台自动检查（关闭后只能手动检查）。默认开。</summary>
    [JsonPropertyName("AutoCheck")]
    public bool AutoCheck { get; set; } = true;
}

public sealed class UpdateOptionsStore
{
    public const string FileName = "update-options.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _path;

    public UpdateOptionsStore(string path) => _path = path;

    public string Path => _path;

    public UpdateOptions Load()
    {
        try
        {
            if (!File.Exists(_path)) return new UpdateOptions();
            return JsonSerializer.Deserialize<UpdateOptions>(File.ReadAllText(_path), Options) ?? new UpdateOptions();
        }
        catch
        {
            // 配置损坏时回到「自动检查 + 自动应用」的默认值，避免静默停更。
            return new UpdateOptions();
        }
    }

    public void Save(UpdateOptions options)
    {
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(options, Options));
            File.Move(temp, _path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
