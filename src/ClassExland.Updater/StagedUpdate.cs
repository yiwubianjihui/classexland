using System.Text.Json;

namespace ClassExland.Updater;

public sealed record StagedFile(string RelativePath, string Sha256);

public sealed class StagedUpdate
{
    public string PluginId { get; set; } = UpdateProtocol.DefaultPluginId;
    public string Version { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string ApiVersion { get; set; } = UpdateProtocol.ExpectedApiVersion;
    public List<StagedFile> Files { get; set; } = new();

    public static StagedUpdate Create(string packagePath, string packageHash, string stagingDirectory, PackageMetadata metadata)
    {
        var files = Directory.EnumerateFiles(stagingDirectory, "*", SearchOption.AllDirectories)
            .Select(path => new StagedFile(Path.GetRelativePath(stagingDirectory, path).Replace('\\', '/'), UpdateProtocol.Sha256File(path)))
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        return new StagedUpdate
        {
            PluginId = metadata.PluginId,
            Version = metadata.Version,
            Sha256 = packageHash,
            ApiVersion = metadata.ApiVersion,
            Files = files
        };
    }

    public void Save(string stagingDirectory)
    {
        File.WriteAllText(Path.Combine(stagingDirectory, ".classexland-update.json"),
            JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static StagedUpdate Load(string stagingDirectory)
        => JsonSerializer.Deserialize<StagedUpdate>(File.ReadAllText(Path.Combine(stagingDirectory, ".classexland-update.json")))
           ?? throw new InvalidDataException("暂存元数据无效。");

    public void Verify(string stagingDirectory)
    {
        if (!string.Equals(Version, UpdateProtocol.NormalizeVersion(Version), StringComparison.Ordinal)
            || Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("暂存元数据无效。");
        var root = Path.GetFullPath(stagingDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files)
        {
            var relative = file.RelativePath.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(relative) || relative.StartsWith('/') || relative.Contains(':')
                || relative.Split('/').Any(part => part is "." or ".." || string.IsNullOrWhiteSpace(part))
                || !seen.Add(relative)) throw new InvalidDataException("暂存文件清单包含不安全路径。");
            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
                throw new InvalidDataException("暂存文件缺失。");
            if (!string.Equals(UpdateProtocol.Sha256File(target), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("暂存文件哈希不匹配。");
        }
        // 拒绝暂存后新增的文件/链接，避免切换时夹带未校验内容。
        foreach (var path in Directory.EnumerateFileSystemEntries(stagingDirectory, "*", SearchOption.AllDirectories))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("暂存目录包含链接。");
            var relative = Path.GetRelativePath(stagingDirectory, path).Replace('\\', '/');
            if (relative == ".classexland-update.json") continue;
            if (Directory.Exists(path)) continue;
            if (!seen.Contains(relative)) throw new InvalidDataException("暂存目录包含未登记文件。");
        }
    }
}
