using System.IO.Compression;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassExland.Updater;

public sealed class PluginUpdateManifest
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("pluginId")] public string PluginId { get; set; } = "";
    [JsonPropertyName("channel")] public string Channel { get; set; } = "";
    [JsonPropertyName("device")] public string Device { get; set; } = "";
    [JsonPropertyName("currentVersion")] public string CurrentVersion { get; set; } = "";
    [JsonPropertyName("latestVersion")] public string LatestVersion { get; set; } = "";
    [JsonPropertyName("minSupportedVersion")] public string MinSupportedVersion { get; set; } = "";
    [JsonPropertyName("updateAvailable")] public bool UpdateAvailable { get; set; }
    [JsonPropertyName("downloadPath")] public string DownloadPath { get; set; } = "";
    [JsonPropertyName("downloadUrl")] public string DownloadUrl { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("releaseUrl")] public string ReleaseUrl { get; set; } = "";
    [JsonPropertyName("publishedAt")] public string PublishedAt { get; set; } = "";
    [JsonPropertyName("cohort")] public string Cohort { get; set; } = "";
    [JsonPropertyName("message")] public string Message { get; set; } = "";
}

public static class UpdateProtocol
{
    public const long MaxPackageBytes = 256L * 1024 * 1024;
    public const long MaxExtractedBytes = 512L * 1024 * 1024;
    public const int MaxEntries = 8192;
    public const string DefaultPluginId = "yibianhui.classexland";
    public const string ExpectedEntrance = "ClassExland.dll";
    public const string ExpectedApiVersion = "2.0.0.0";

    public static byte[] ComputeHmac(byte[] content, string secret)
    {
        ArgumentNullException.ThrowIfNull(content);
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), content);
    }

    public static bool VerifyHmac(byte[] content, string? signature, string secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(signature)) return false;
        var value = signature.Trim();
        if (value.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        if (value.Length != 64 || !value.All(Uri.IsHexDigit)) return false;
        return CryptographicOperations.FixedTimeEquals(ComputeHmac(content, secret), Convert.FromHexString(value));
    }

    public static PluginUpdateManifest ParseManifest(byte[] content, string? signature, string secret,
        string currentVersion, string pluginId = DefaultPluginId, string apiVersion = ExpectedApiVersion)
    {
        if (string.IsNullOrWhiteSpace(secret)) throw new InvalidDataException("自动更新要求配置 HMAC 密钥。");
        if (!VerifyHmac(content, signature, secret)) throw new InvalidDataException("更新清单 HMAC 校验失败。");
        var manifest = JsonSerializer.Deserialize<PluginUpdateManifest>(content, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        }) ?? throw new InvalidDataException("更新清单为空。");
        if (!manifest.Ok) throw new InvalidDataException("服务器未提供可用更新。");
        if (!string.Equals(manifest.PluginId, pluginId, StringComparison.Ordinal)) throw new InvalidDataException("更新清单插件 ID 不匹配。");
        if (!TryParseVersion(manifest.LatestVersion, out _)) throw new InvalidDataException("更新清单版本号无效。");
        if (!TryParseVersion(currentVersion, out var current)) throw new InvalidDataException("当前插件版本无效。");
        if (!TryParseVersion(manifest.MinSupportedVersion, out _)) throw new InvalidDataException("最低支持版本无效。");
        if (CompareVersions(currentVersion, manifest.MinSupportedVersion) < 0) throw new InvalidDataException("当前版本低于远端最低支持版本，请手动安装。");
        if (manifest.UpdateAvailable != (CompareVersions(manifest.LatestVersion, currentVersion) != 0)) throw new InvalidDataException("更新清单版本状态自相矛盾。");
        if (!manifest.UpdateAvailable) return manifest;
        if (manifest.Sha256.Length != 64 || !manifest.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("更新包 SHA256 无效。");
        if (manifest.Size is < 1 or > MaxPackageBytes) throw new InvalidDataException("更新包大小超出安全限制。");
        if (string.IsNullOrWhiteSpace(manifest.DownloadPath) && !Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out _))
            throw new InvalidDataException("更新清单缺少下载地址。");
        _ = apiVersion;
        return manifest;
    }

    public static bool TryParseVersion(string? value, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        var dash = text.IndexOf('-');
        if (dash >= 0) text = text[..dash];
        return Version.TryParse(text, out version!);
    }

    public static int CompareVersions(string left, string right)
    {
        if (!TryParseVersion(left, out var a) || !TryParseVersion(right, out var b)) throw new ArgumentException("版本号无效。");
        var core = a.CompareTo(b);
        if (core != 0) return core;
        var leftText = left.Trim().TrimStart('v', 'V');
        var rightText = right.Trim().TrimStart('v', 'V');
        var leftDash = leftText.IndexOf('-');
        var rightDash = rightText.IndexOf('-');
        var leftPre = leftDash < 0 ? null : leftText[(leftDash + 1)..];
        var rightPre = rightDash < 0 ? null : rightText[(rightDash + 1)..];
        if (leftPre is null && rightPre is null) return 0;
        if (leftPre is null) return 1;
        if (rightPre is null) return -1;
        return ComparePrerelease(leftPre, rightPre);
    }

    private static int ComparePrerelease(string left, string right)
    {
        var a = left.Split('.');
        var b = right.Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var aNumber = ulong.TryParse(a[i], out var an);
            var bNumber = ulong.TryParse(b[i], out var bn);
            var comparison = aNumber && bNumber ? an.CompareTo(bn)
                : aNumber != bNumber ? (aNumber ? -1 : 1)
                : StringComparer.OrdinalIgnoreCase.Compare(a[i], b[i]);
            if (comparison != 0) return comparison;
        }
        return a.Length.CompareTo(b.Length);
    }

    public static string NormalizeVersion(string value)
        => TryParseVersion(value, out var parsed) ? parsed.ToString() : value.Trim();

    public static string HashPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())))[..16];
    }

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>从 zip 校验并提取到同卷暂存目录；所有条目先完整验证，再落盘。</summary>
    public static PackageMetadata ExtractPackage(string packagePath, string expectedHash, string pluginId,
        string apiVersion, string destinationDirectory)
    {
        var info = new FileInfo(packagePath);
        if (info.Length is < 1 or > MaxPackageBytes) throw new InvalidDataException("更新包大小超出安全限制。");
        using (var stream = info.OpenRead())
        {
            if (!string.Equals(Sha256Stream(stream), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包 SHA256 不匹配。");
        }
        using var archive = System.IO.Compression.ZipFile.OpenRead(packagePath);
        if (archive.Entries.Count is < 2 or > MaxEntries) throw new InvalidDataException("更新包条目数量异常。");
        var root = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var files = new List<(ZipArchiveEntry Entry, string Target)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('/') || name.Contains(':')
                || name.Split('/').Any(IsUnsafePathSegment))
                throw new InvalidDataException("更新包包含不安全路径。");
            if (entry.ExternalAttributes is var attrs && (attrs >> 16 & 0xF000) == 0xA000)
                throw new InvalidDataException("更新包不允许符号链接。");
            if (!names.Add(name)) throw new InvalidDataException("更新包包含重复条目。");
            if (name.EndsWith('/')) continue;
            if (entry.Length > MaxExtractedBytes || total + entry.Length > MaxExtractedBytes)
                throw new InvalidDataException("更新包解压体积超出安全限制。");
            total += entry.Length;
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新包路径穿越。");
            files.Add((entry, target));
        }
        Directory.CreateDirectory(destinationDirectory);
        foreach (var (entry, target) in files)
        {
            var parent = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(parent);
            using var source = entry.Open();
            using var destination = File.Create(target);
            source.CopyTo(destination);
        }
        var manifest = ReadPluginManifest(Path.Combine(root, "manifest.yml"));
        ValidatePluginManifest(manifest, pluginId, apiVersion);
        var entranceAssembly = manifest["entranceAssembly"];
        var entranceName = Path.GetFileName(entranceAssembly);
        if (!string.Equals(entranceName, ExpectedEntrance, StringComparison.OrdinalIgnoreCase) || entranceName != entranceAssembly)
            throw new InvalidDataException("入口程序集不是 ClassExland.dll。");
        if (!File.Exists(Path.Combine(root, entranceName))) throw new InvalidDataException("更新包缺少入口程序集。");
        using var assemblyStream = File.OpenRead(Path.Combine(root, entranceName));
        using var pe = new System.Reflection.PortableExecutable.PEReader(assemblyStream);
        var metadata = pe.GetMetadataReader();
        if (!metadata.IsAssembly) throw new InvalidDataException("入口文件不是 .NET 程序集。");
        var definition = metadata.GetAssemblyDefinition();
        var assemblyName = metadata.GetString(definition.Name);
        if (!string.Equals(assemblyName, Path.GetFileNameWithoutExtension(entranceName), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("入口 DLL 的 AssemblyName 与清单不匹配。");
        return new PackageMetadata(pluginId, NormalizeVersion(manifest["version"]), apiVersion, entranceName, assemblyName);
    }

    private static bool IsUnsafePathSegment(string part)
    {
        if (part is "." or ".." || string.IsNullOrWhiteSpace(part) || part.EndsWith(' ') || part.EndsWith('.')) return true;
        var stem = part.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            or "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or "COM6" or "COM7" or "COM8" or "COM9"
            or "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9";
    }

    public static Dictionary<string, string> ReadPluginManifest(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#') || line.StartsWith(' ') || line.StartsWith('\t')) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) throw new InvalidDataException("插件清单格式无效。");
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                value = value[1..^1];
            if (!result.TryAdd(key, value)) throw new InvalidDataException("插件清单包含重复键。");
        }
        return result;
    }

    public static void ValidatePluginManifest(IReadOnlyDictionary<string, string> manifest, string pluginId, string apiVersion)
    {
        if (!manifest.TryGetValue("id", out var id) || id != pluginId) throw new InvalidDataException("包内插件 ID 不匹配。");
        if (!manifest.TryGetValue("version", out var version) || !TryParseVersion(version, out _)) throw new InvalidDataException("包内版本无效。");
        if (!manifest.TryGetValue("apiVersion", out var api) || NormalizeVersion(api) != NormalizeVersion(apiVersion))
            throw new InvalidDataException("包内 apiVersion 不兼容。");
        if (!manifest.TryGetValue("entranceAssembly", out var entrance) || string.IsNullOrWhiteSpace(entrance))
            throw new InvalidDataException("包内入口程序集缺失。");
    }

    private static string Sha256Stream(Stream stream)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }
}

public sealed record PackageMetadata(string PluginId, string Version, string ApiVersion, string EntranceAssembly, string AssemblyName);
