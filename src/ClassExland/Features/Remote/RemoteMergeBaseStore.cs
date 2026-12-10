using ClassExland.Contracts;

namespace ClassExland.Features.Remote;

/// <summary>
/// 缓存「上次同步时服务端的原文」，作为下一次逐文件三方合并的共同祖先（base）。
///
/// 目录：<c>Backups/merge-base/&lt;commitId&gt;/&lt;文件名&gt;</c>，只保留最近 3 个提交。
/// 只存插件白名单文件（7 个），不存核心配置、不存 token。
/// 基线丢失时（升级/清理）由调用方退化为「哈希未变则采用远端」的保守策略。
/// </summary>
public sealed class RemoteMergeBaseStore
{
    private const int KeepCommits = 3;
    private readonly string _root;

    public RemoteMergeBaseStore(IPluginPaths paths)
        => _root = Path.Combine(paths.BackupDirectory, "merge-base");

    public string Root => _root;

    /// <summary>读取某个提交的 base 原文；提交为空或目录不存在时返回空表。</summary>
    public IReadOnlyDictionary<string, string> Load(string commitId)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(commitId)) return result;
        try
        {
            var dir = Path.Combine(_root, SafeName(commitId));
            if (!Directory.Exists(dir)) return result;
            foreach (var file in Directory.GetFiles(dir))
            {
                var name = Path.GetFileName(file);
                if (!RemoteLocalSnapshot.FileNames.Contains(name, StringComparer.Ordinal)) continue;
                try { result[name] = File.ReadAllText(file); } catch { /* 单个文件读失败忽略 */ }
            }
        }
        catch
        {
            // 读取失败按「没有 base」处理，调用方会退化为保守策略。
        }
        return result;
    }

    /// <summary>保存本次远端树作为下一轮 base，并清理旧提交目录。</summary>
    public void Save(string commitId, IReadOnlyDictionary<string, string> files)
    {
        if (string.IsNullOrWhiteSpace(commitId) || files.Count == 0) return;
        try
        {
            var dir = Path.Combine(_root, SafeName(commitId));
            Directory.CreateDirectory(dir);
            foreach (var pair in files)
            {
                if (!RemoteLocalSnapshot.FileNames.Contains(pair.Key, StringComparer.Ordinal)) continue;
                var target = Path.Combine(dir, pair.Key);
                var tmp = target + ".tmp";
                File.WriteAllText(tmp, pair.Value, new System.Text.UTF8Encoding(false));
                File.Move(tmp, target, overwrite: true);
            }
            Prune();
        }
        catch
        {
            // base 缓存失败不影响主流程；下一轮会退化为保守策略。
        }
    }

    private void Prune()
    {
        try
        {
            var dirs = Directory.GetDirectories(_root)
                .Select(path => new { path, time = Directory.GetLastWriteTimeUtc(path) })
                .OrderByDescending(item => item.time)
                .Skip(KeepCommits)
                .ToList();
            foreach (var item in dirs)
            {
                try { Directory.Delete(item.path, recursive: true); } catch { /* 占用则下次再删 */ }
            }
        }
        catch
        {
            // 清理失败不影响正确性。
        }
    }

    private static string SafeName(string value)
    {
        var chars = value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }
}
