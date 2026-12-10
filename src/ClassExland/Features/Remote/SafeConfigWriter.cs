using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClassExland.Contracts;

namespace ClassExland.Features.Remote;

/// <summary>
/// 备份 → 校验 → 原子写 → 失败回滚 的底层文件操作。
/// 所有 ClassIsland 核心配置与插件配置的写入都必须经过这里。
/// </summary>
public sealed class SafeConfigWriter
{
    private readonly IPluginPaths _paths;

    public SafeConfigWriter(IPluginPaths paths)
    {
        _paths = paths;
    }

    /// <summary>备份根目录（changes/ 与 diffs/ 都在这里），供 diff 备份使用。</summary>
    public string BackupDirectory => _paths.BackupDirectory;

    public static bool IsValidJson(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return false;
        try
        {
            using var _ = JsonDocument.Parse(content);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string ComputeHash(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream));
        }
        catch
        {
            return "";
        }
    }

    /// <summary>整份备份单个文件到 BackupDirectory，返回备份路径。</summary>
    public string BackupFile(string path)
    {
        try
        {
            Directory.CreateDirectory(_paths.BackupDirectory);
            var name = Path.GetFileName(path);
            var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff");
            var backup = Path.Combine(_paths.BackupDirectory, $"{name}.{stamp}.bak");
            File.Copy(path, backup, overwrite: false);
            return backup;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>单次快照最多备份的文件数（白名单本身只有 11 个，留足余量）。</summary>
    public const int MaxSnapshotFiles = 50;

    /// <summary>单次快照总字节上限 8 MB；插件的配置都是几十 KB 级，超过说明混入了日志/音频。</summary>
    public const long MaxSnapshotBytes = 8L * 1024 * 1024;

    /// <summary>
    /// 同步前快照：只备份白名单里的插件配置与核心配置，**绝不递归配置目录**。
    ///
    /// 历史缺陷（1.0.0.24 及以前）：这里原来是「把整个 ConfigDirectory 拷进
    /// ConfigDirectory/Backups/full-*」，而 Backups 又在 ConfigDirectory 里面，
    /// 于是每备份一次就把全部历史备份再复制一遍，目录层数与文件数指数增长
    /// （19 号机曾达到 84017 个文件、最深 1547 层），同步因此永远跑不完。
    /// </summary>
    public SnapshotBackup BackupSnapshotFiles()
    {
        var copied = new List<string>();
        var skipped = new List<string>();
        long bytes = 0;
        var dest = "";
        try
        {
            Directory.CreateDirectory(_paths.BackupDirectory);
            var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff");
            dest = Path.Combine(_paths.BackupDirectory, $"snap-{stamp}");
            Directory.CreateDirectory(dest);

            // 备份范围恒为全量（含核心配置）：这是覆盖前的本地安全网，与指纹作用域无关。
            foreach (var path in RemoteLocalSnapshot.AllLocalPaths(_paths, true))
            {
                var name = Path.GetFileName(path);
                if (copied.Count >= MaxSnapshotFiles)
                {
                    skipped.Add(name + "（超出文件数上限）");
                    continue;
                }
                if (!File.Exists(path)) continue;
                long length;
                try { length = new FileInfo(path).Length; }
                catch { skipped.Add(name + "（读取失败）"); continue; }
                if (bytes + length > MaxSnapshotBytes)
                {
                    skipped.Add(name + "（超出总量上限）");
                    continue;
                }
                try
                {
                    File.Copy(path, Path.Combine(dest, name), overwrite: true);
                    copied.Add(name);
                    bytes += length;
                }
                catch (Exception ex)
                {
                    skipped.Add($"{name}（{ex.GetType().Name}）");
                }
            }

            if (copied.Count == 0)
            {
                TryDeleteDirectory(dest);
                return new SnapshotBackup("", 0, 0, skipped);
            }
            return new SnapshotBackup(dest, copied.Count, bytes, skipped);
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrEmpty(dest)) TryDeleteDirectory(dest);
            skipped.Add(ex.GetType().Name + ": " + ex.Message);
            return new SnapshotBackup("", 0, 0, skipped);
        }
    }

    /// <summary>删除文件前先备份；文件不存在视为成功。</summary>
    public ApplyFileResult DeleteFile(string path)
    {
        var result = new ApplyFileResult { Path = path };
        try
        {
            if (!File.Exists(path))
            {
                result.Ok = true;
                result.Message = "文件不存在，无需删除";
                return result;
            }
            result.BackupPath = BackupFile(path);
            File.Delete(path);
            result.Ok = true;
            result.Message = "已删除（已备份）";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = $"{ex.GetType().Name}: {ex.Message}";
            return result;
        }
    }

    /// <summary>校验内容后原子写入；失败时返回带原因的结果，绝不留下半截文件。</summary>
    public ApplyFileResult ApplyFile(string path, string content, bool validateJson = true)
    {
        var result = new ApplyFileResult { Path = path };
        try
        {
            if (validateJson && !IsValidJson(content))
            {
                result.Message = "内容不是合法 JSON，拒绝写入";
                return result;
            }

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            result.BackupPath = BackupFile(path);

            var tmp = path + ".cex-tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            if (validateJson && !IsValidJson(File.ReadAllText(tmp)))
            {
                TryDelete(tmp);
                result.Message = "临时文件校验失败，已放弃写入";
                return result;
            }

            File.Move(tmp, path, overwrite: true);
            result.Ok = true;
            result.Message = "ok";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = $"{ex.GetType().Name}: {ex.Message}";
            return result;
        }
    }

    /// <summary>从备份回滚所有已应用文件；返回是否全部成功。</summary>
    public bool RollbackAll(IEnumerable<ApplyFileResult> applied)
    {
        var allOk = true;
        foreach (var item in applied)
        {
            try
            {
                if (string.IsNullOrEmpty(item.BackupPath) || !File.Exists(item.BackupPath))
                {
                    // 没有备份（原本不存在的新文件）→ 直接删除即可。
                    TryDelete(item.Path);
                    continue;
                }
                var dir = Path.GetDirectoryName(item.Path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Copy(item.BackupPath, item.Path, overwrite: true);
            }
            catch
            {
                allOk = false;
            }
        }
        return allOk;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}

/// <summary>
/// 快照备份结果。<see cref="Ok"/> 为 false 时调用方应记录审计但不应中止同步——
/// 配置快照只是回滚依据，真正覆盖前的逐文件 diff 备份仍会做。
/// </summary>
public sealed record SnapshotBackup(string Directory, int Files, long Bytes, IReadOnlyList<string> Skipped)
{
    public bool Ok => Files > 0;

    public string Describe() => Files == 0
        ? "无文件可备份" + (Skipped.Count > 0 ? $"（跳过 {Skipped.Count} 项）" : "")
        : $"{Files} 个文件、{Bytes / 1024} KB" + (Skipped.Count > 0 ? $"（跳过 {Skipped.Count} 项）" : "");
}
