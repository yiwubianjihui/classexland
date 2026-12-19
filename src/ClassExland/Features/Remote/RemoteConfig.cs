using System.Text.Json;
using System.Text.Json.Serialization;
using ClassExland.Contracts;

namespace ClassExland.Features.Remote;

/// <summary>
/// 远程同步的外部配置（remote.json）。服务器地址与令牌只在这里出现，绝不写进代码。
/// 默认整体关闭，避免误配置导致对外请求或核心配置被改。
/// </summary>
public sealed class RemoteConfig
{
    /// <summary>一键停用总开关。</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// 界面锁定（默认开）：设置页只读，不提供「立即同步 / 上传」等写操作，也不能关闭同步。
    /// 防止学生随手点坏；所有开关只认 remote.json。
    /// </summary>
    public bool LockUi { get; set; } = true;

    /// <summary>服务器根地址，必须是 https；同时作为证书与 Host 的规范域名。</summary>
    public string ServerUrl { get; set; } = "";

    /// <summary>当前优先连接的地址；可为 IP。留空时使用 ServerUrl，原域名仍保留。</summary>
    public string ActiveServerUrl { get; set; } = "";

    /// <summary>按顺序尝试的备用服务器根地址，同样必须是 https。</summary>
    public List<string> BackupServerUrls { get; set; } = new();

    /// <summary>清单路径（相对 ServerUrl）。</summary>
    public string ManifestPath { get; set; } = "/config/manifest.json";

    /// <summary>
    /// 设备名。同一个远程站上按名字区分多台教室电脑（每台只有自己那份快照与指令队列）。
    /// 留空表示「不指定」：服务器上只有一台设备时照样能用，多台时会提示你填。
    /// </summary>
    public string DeviceName { get; set; } = "";

    /// <summary>定期轮询间隔（秒）。每次轮询同时检查服务端新版本与本地变更。</summary>
    public int PollIntervalSeconds { get; set; } = 60;

    /// <summary>指令队列的独立轮询间隔（秒），比配置同步快得多，默认 10 秒。</summary>
    public int CommandPollSeconds { get; set; } = 10;

    /// <summary>本地配置有变化时自动上传（首次安装也会把现有配置整体传上去）。</summary>
    public bool AutoUpload { get; set; } = true;

    /// <summary>
    /// 云端优先：服务端有新版本时，即使本机有未上报改动也以云端为准。
    /// 覆盖前会先把本机改动上传为待审候选并做快照，避免改动凭空消失。
    /// </summary>
    public bool CloudWins { get; set; } = true;

    /// <summary>上传端点路径；留空时按清单路径推导（manifest.php → upload.php）。</summary>
    public string UploadPath { get; set; } = "/remote/upload.php";

    /// <summary>Bearer 令牌，不写进代码。</summary>
    public string BearerToken { get; set; } = "";

    /// <summary>可选 HMAC-SHA256 签名密钥；留空则不校验签名。</summary>
    public string HmacSecret { get; set; } = "";

    /// <summary>单次请求超时（秒）。</summary>
    public int FetchTimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// 出站代理策略：<c>off</c>（默认，直连）/ <c>system</c>（跟随系统代理）/ <c>url</c>（用 <see cref="ProxyUrl"/>）。
    ///
    /// 默认 off 的原因：教室机常年装本地代理（127.0.0.1:7892），代理软件退出后系统代理设置仍在，
    /// 请求会全部变成「目标计算机积极拒绝」，同步看起来像卡死。
    /// </summary>
    public string ProxyMode { get; set; } = "off";

    /// <summary>ProxyMode=url 时使用的代理地址，例如 http://127.0.0.1:7890。</summary>
    public string ProxyUrl { get; set; } = "";

    /// <summary>是否应用完整配置快照。快照包含插件配置。</summary>
    public bool EnableSnapshotSync { get; set; } = true;

    /// <summary>是否同步 ClassIsland 核心配置（Settings.json / Profiles）。高风险，需显式开启。</summary>
    public bool EnableCoreConfigSync { get; set; } = false;

    /// <summary>是否执行远程指令队列（经 ICommandDispatcher，与 CLI 共用命令层）。</summary>
    public bool EnableCommandQueue { get; set; } = true;

    /// <summary>
    /// 高级控制开关（默认关闭，高风险）：允许通过命令队列下发 <c>advanced.exec</c>
    /// 以 PowerShell 脚本操作设备，并可按需请求 Windows 管理员权限（UAC）。
    /// 仅用于明确信任的教室机（如调整 LuckyPicker 名单读音、整理设备文件）；
    /// 面向公众的默认配置始终为 false，未开启时所有 advanced.* 命令一律拒绝。
    /// </summary>
    public bool EnableAdvancedControl { get; set; } = false;

    public LoopbackWebConfig Loopback { get; set; } = new();

    public static RemoteConfig Sanitize(RemoteConfig? raw)
    {
        var c = raw ?? new RemoteConfig();
        c.ServerUrl = (c.ServerUrl ?? "").Trim().TrimEnd('/');
        c.ActiveServerUrl = (c.ActiveServerUrl ?? "").Trim().TrimEnd('/');
        if (c.ActiveServerUrl.Equals(c.ServerUrl, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(c.ActiveServerUrl, UriKind.Absolute, out var activeUri)
            || !activeUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            c.ActiveServerUrl = "";
        c.BackupServerUrls = (c.BackupServerUrls ?? new List<string>())
            .Select(url => (url ?? "").Trim().TrimEnd('/'))
            .Where(url => url.Length > 0
                          && !url.Equals(c.ServerUrl, StringComparison.OrdinalIgnoreCase)
                          && !url.Equals(c.ActiveServerUrl, StringComparison.OrdinalIgnoreCase)
                          && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                          && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        c.ManifestPath = string.IsNullOrWhiteSpace(c.ManifestPath) ? "/config/manifest.json" : c.ManifestPath.Trim();
        if (!c.ManifestPath.StartsWith('/')) c.ManifestPath = "/" + c.ManifestPath;
        c.DeviceName = SanitizeDeviceName(c.DeviceName);
        // 老服务端清单里会带正确的 uploadPath；配置里留空/旧值时按清单路径推导一次。
        if (string.IsNullOrWhiteSpace(c.UploadPath) || c.UploadPath == "/remote/upload.php")
        {
            c.UploadPath = c.ManifestPath.EndsWith("manifest.php", StringComparison.OrdinalIgnoreCase)
                ? c.ManifestPath[..^"manifest.php".Length] + "upload.php"
                : "/remote/upload.php";
        }
        c.UploadPath = c.UploadPath.Trim();
        if (!c.UploadPath.StartsWith('/')) c.UploadPath = "/" + c.UploadPath;
        c.PollIntervalSeconds = c.PollIntervalSeconds is < 15 or > 3600 ? 60 : c.PollIntervalSeconds;
        c.CommandPollSeconds = c.CommandPollSeconds is < 5 or > 3600 ? 10 : c.CommandPollSeconds;
        c.BearerToken ??= "";
        c.HmacSecret ??= "";
        c.FetchTimeoutSeconds = c.FetchTimeoutSeconds is < 1 or > 120 ? 15 : c.FetchTimeoutSeconds;
        c.ProxyMode = (c.ProxyMode ?? "").Trim().ToLowerInvariant();
        if (c.ProxyMode is not ("off" or "system" or "url")) c.ProxyMode = "off";
        c.ProxyUrl = (c.ProxyUrl ?? "").Trim();
        if (c.ProxyMode == "url"
            && !(Uri.TryCreate(c.ProxyUrl, UriKind.Absolute, out var proxyUri)
                 && (proxyUri.Scheme == Uri.UriSchemeHttp || proxyUri.Scheme == Uri.UriSchemeHttps)))
        {
            // 配了 url 但地址不合法：回落直连，绝不因为一个错字把同步全掐死。
            c.ProxyMode = "off";
            c.ProxyUrl = "";
        }
        c.Loopback ??= new LoopbackWebConfig();
        c.Loopback = LoopbackWebConfig.Sanitize(c.Loopback);
        return c;
    }

    /// <summary>配置是否足以发起同步：启用 + https 地址 + 令牌齐全。</summary>
    public bool CanSync()
        => Enabled
           && Uri.TryCreate(ServerUrl, UriKind.Absolute, out var uri)
           && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
           && !string.IsNullOrWhiteSpace(BearerToken);

    /// <summary>设备名只留可打印字符，最长 40——和服务端 <c>cx_device_name()</c> 对齐。</summary>
    public static string SanitizeDeviceName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
            if (sb.Length >= 40) break;
        }
        return sb.ToString().Trim();
    }
}

public sealed class LoopbackWebConfig
{
    /// <summary>Loopback 管理页开关。</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>仅监听 127.0.0.1 的端口。绝不绑定 0.0.0.0。</summary>
    public int Port { get; set; } = 18765;

    /// <summary>访问管理页所需的 Bearer 令牌。</summary>
    public string Token { get; set; } = "";

    public static LoopbackWebConfig Sanitize(LoopbackWebConfig? raw)
    {
        var c = raw ?? new LoopbackWebConfig();
        c.Port = c.Port is < 1024 or > 65535 ? 18765 : c.Port;
        c.Token ??= "";
        return c;
    }
}

public sealed class RemoteConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;

    public RemoteConfigStore(IPluginPaths paths)
    {
        _path = paths.Get(ConfigFiles.Remote);
    }

    public RemoteConfig Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                // 首次运行生成安全默认模板（关闭状态，不含任何地址/令牌）。
                Save(RemoteConfig.Sanitize(new RemoteConfig()));
                return RemoteConfig.Sanitize(new RemoteConfig());
            }
            var cfg = JsonSerializer.Deserialize<RemoteConfig>(File.ReadAllText(_path), JsonOptions);
            return RemoteConfig.Sanitize(cfg);
        }
        catch
        {
            return RemoteConfig.Sanitize(new RemoteConfig());
        }
    }

    public bool Save(RemoteConfig config)
    {
        try
        {
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(RemoteConfig.Sanitize(config), JsonOptions));
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// 远程站上登记的一台设备（只有名字与元数据，不含任何配置内容）。
/// 设置页的「选择设备」下拉用 <see cref="Display"/> 展示。
/// </summary>
public sealed class RemoteDeviceInfo
{
    public RemoteDeviceInfo(string name, string note, string version, string lastSeen)
    {
        Name = name;
        Note = note;
        Version = version;
        LastSeen = lastSeen;
    }

    public string Name { get; }
    public string Note { get; }
    public string Version { get; }
    public string LastSeen { get; }

    /// <summary>下拉里显示的一行：名字 +（备注 / 未发布 / 从未拉取）。</summary>
    public string Display
    {
        get
        {
            var bits = new List<string>();
            if (!string.IsNullOrWhiteSpace(Note)) bits.Add(Note);
            if (string.IsNullOrWhiteSpace(Version)) bits.Add("未发布");
            if (string.IsNullOrWhiteSpace(LastSeen)) bits.Add("从未拉取");
            return bits.Count == 0 ? Name : $"{Name}（{string.Join(" · ", bits)}）";
        }
    }
}
