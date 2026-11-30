using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClassExland.Contracts;
using ClassExland.Features.Remote;

namespace ClassExland.Features.Bridge;

public sealed partial class CommandDispatcher
{
    private const long MaxSnapshotFileBytes = 16 * 1024 * 1024;
    private const int MaxVersionEntries = 50;

    /// <summary>Web 版本管理只处理这些配置；bridge.json/remote.json/lucky.json 等不进入 diff 或回滚。</summary>
    private static IReadOnlyList<string> SafeVersionFiles() => new[]
    {
        ConfigFiles.Bell, ConfigFiles.Duty, ConfigFiles.Activity,
        ConfigFiles.Layout, ConfigFiles.CoreSnapshot
    };

    private Task<CommandResult> QueryWebCommandsAsync(CommandRequest r, CancellationToken ct)
        => Task.FromResult(Ok(new
        {
            source = "loopback-whitelist",
            definitions = LoopbackCommandCatalog.Definitions
        }));

    private async Task<CommandResult> QueryConfigVersionsAsync(CommandRequest r, CancellationToken ct)
    {
        var remote = await ReadRemoteVersionSummaryAsync(ct).ConfigureAwait(false);
        return Ok(new
        {
            pluginVersion = typeof(CommandDispatcher).Assembly.GetName().Version?.ToString() ?? "1.0.0.0",
            localFingerprint = ComputeLocalFingerprint(),
            sensitiveFilesExcluded = true,
            localVersions = ListLocalVersions(),
            remote
        });
    }

    private Task<CommandResult> QueryConfigVersionDiffAsync(CommandRequest r, CancellationToken ct)
    {
        var id = GetArg(r, "version") ?? GetArg(r, "id") ?? GetArg(r, "from");
        if (string.IsNullOrWhiteSpace(id))
            return Task.FromResult(Fail(ExitCodes.Validation, "缺少 --version <本机快照 ID>"));

        var files = ReadLocalVersion(id, out var error);
        if (files is null)
            return Task.FromResult(Fail(ExitCodes.Validation, error ?? "无法读取本机快照"));

        var diffs = new List<object>();
        var changed = 0;
        foreach (var file in SafeVersionFiles())
        {
            files.TryGetValue(file, out var before);
            var after = _store.ReadRaw(file);
            var status = before is null && after is null ? "missing"
                : before is null ? "added"
                : after is null ? "removed"
                : string.Equals(before, after, StringComparison.Ordinal) ? "same" : "changed";
            if (status is "added" or "removed" or "changed") changed++;
            if (status is "same" or "missing") continue;

            var diff = UnifiedDiff.Create(before ?? "", after ?? "", "snapshot/" + file, "current/" + file);
            diffs.Add(new
            {
                file,
                status,
                diff = diff.Ok ? diff.Text : "[diff 不可用] " + BridgeRedaction.SanitizeText(diff.Error)
            });
        }

        return Task.FromResult(Ok(new
        {
            version = id.Trim(),
            changedCount = changed,
            sensitiveFilesExcluded = true,
            diffs
        }));
    }

    private Task<CommandResult> WriteConfigSnapshotAsync(CommandRequest r, CancellationToken ct)
    {
        if (!r.Apply) return Task.FromResult(Preview(new { action = "create safe config snapshot", files = SafeVersionFiles() }));
        try
        {
            var path = _store.BackupAll(SafeVersionFiles());
            return Task.FromResult(Ok(new
            {
                path,
                id = Path.GetFileName(path),
                size = new FileInfo(path).Length,
                sensitiveFilesExcluded = true
            }));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Fail(ExitCodes.Validation, "创建安全快照失败：" + BridgeRedaction.SanitizeText(ex.Message)));
        }
    }

    private async Task<CommandResult> WriteConfigRollbackAsync(CommandRequest r, CancellationToken ct)
    {
        var id = GetArg(r, "version") ?? GetArg(r, "id") ?? GetArg(r, "from");
        if (string.IsNullOrWhiteSpace(id))
            return Fail(ExitCodes.Validation, "缺少 --version <本机快照 ID>");

        var files = ReadLocalVersion(id, out var error);
        if (files is null) return Fail(ExitCodes.Validation, error ?? "无法读取本机快照");
        var targets = SafeVersionFiles().Where(files.ContainsKey).ToArray();
        if (targets.Length == 0) return Fail(ExitCodes.Validation, "快照中没有可安全恢复的配置");

        if (!r.Apply)
            return Preview(new
            {
                action = "rollback safe local config",
                version = id.Trim(),
                files = targets,
                skipped = SafeVersionFiles().Except(targets).ToArray(),
                sensitiveFilesExcluded = true
            });

        try
        {
            // 全部校验通过后才开始写，避免恢复一半才发现 JSON 损坏。
            foreach (var file in targets) FileStore.ValidateSchema(file, files[file]);
            var safety = _store.BackupAll(SafeVersionFiles());
            var writer = TryResolveInterface("ClassExland.Features.Remote.SafeConfigWriter") as SafeConfigWriter;
            if (writer is not null)
            {
                var applied = new List<ApplyFileResult>();
                foreach (var file in targets)
                {
                    var result = writer.ApplyFile(_paths.Get(file), files[file]);
                    applied.Add(result);
                    if (!result.Ok)
                    {
                        writer.RollbackAll(applied.Where(x => x.Ok));
                        return Fail(ExitCodes.Validation, $"回滚 {file} 失败：{BridgeRedaction.SanitizeText(result.Message)}");
                    }
                }
            }
            else
            {
                // 未注册 Remote 的安全写入器时，保留 Bridge 原有的离线写保护。
                FileStore.AssertHostNotRunning();
                var previous = targets.ToDictionary(f => f, f => _store.ReadRaw(f), StringComparer.Ordinal);
                var written = new List<string>();
                try
                {
                    foreach (var file in targets)
                    {
                        _store.WriteRaw(file, files[file]);
                        written.Add(file);
                    }
                }
                catch
                {
                    foreach (var file in written.AsEnumerable().Reverse())
                    {
                        try
                        {
                            if (previous[file] is null) _store.Delete(file);
                            else _store.WriteRaw(file, previous[file]!);
                        }
                        catch { /* 保留 safety 快照供人工恢复 */ }
                    }
                    throw;
                }
            }

            var bellRefreshed = targets.Contains(ConfigFiles.Bell) && RefreshBellAfterWrite();
            var layoutReapplied = targets.Contains(ConfigFiles.Layout) && await ReloadLayoutAsync(ct).ConfigureAwait(false);
            return Ok(new
            {
                version = id.Trim(),
                restored = targets,
                skipped = SafeVersionFiles().Except(targets).ToArray(),
                safetyBackup = safety,
                writer = writer is not null ? "SafeConfigWriter" : "FileStore",
                bellRefreshed,
                layoutReapplied,
                sensitiveFilesExcluded = true,
                note = "远程状态未改写；可立即同步或上传使服务端与本机收敛。"
            });
        }
        catch (CommandAbortedException ex)
        {
            return Fail(ex.ExitCode, ex.Message);
        }
        catch (Exception ex)
        {
            return Fail(ExitCodes.Validation, "回滚失败：" + BridgeRedaction.SanitizeText(ex.Message));
        }
    }

    private async Task<CommandResult> QueryRemoteVersionsAsync(CommandRequest r, CancellationToken ct)
    {
        var summary = await ReadRemoteVersionSummaryAsync(ct).ConfigureAwait(false);
        return Ok(summary);
    }

    private async Task<CommandResult> QueryRemoteVersionDiffAsync(CommandRequest r, CancellationToken ct)
    {
        var from = GetArg(r, "from") ?? GetArg(r, "version") ?? GetArg(r, "id");
        var to = GetArg(r, "to") ?? GetArg(r, "toVersion");
        if (string.IsNullOrWhiteSpace(from)) return Fail(ExitCodes.Validation, "缺少 --from <远程版本 ID>");
        if (!IsRemoteCommitId(from)) return Fail(ExitCodes.Validation, "远程版本 ID 必须是 64 位 SHA-256 提交 ID");

        var service = ResolveRemoteSyncService();
        if (string.IsNullOrWhiteSpace(to))
        {
            var page = await TryInvokeAsync(service, "GetVersionsAsync", new object?[] { 0, 1 }, ct).ConfigureAwait(false) as RemoteVersionPage;
            to = page?.Head ?? page?.CurrentVersion;
        }
        if (!IsRemoteCommitId(to)) return Fail(ExitCodes.Validation, "缺少 --to <远程版本 ID>，且无法读取当前历史 head");
        if (string.Equals(from!.Trim(), to!.Trim(), StringComparison.OrdinalIgnoreCase))
            return Fail(ExitCodes.Validation, "请选择两个不同的远程版本");

        var result = await TryInvokeAsync(service, "GetVersionDiffAsync", new object?[] { from!.Trim(), to!.Trim() }, ct).ConfigureAwait(false) as RemoteVersionDiff;
        if (result is null)
            return Fail(ExitCodes.IpcUnavailable, "Remote 服务未提供版本 diff 接口；请升级 Remote 模块或使用本机快照 diff。");
        if (!result.Ok) return Fail(ExitCodes.Validation, result.Message);

        return Ok(new
        {
            ok = true,
            fromVersion = result.FromVersion,
            toVersion = result.ToVersion,
            diffs = result.Changes.Select(x => new { file = x.Key, diff = x.Value })
        });
    }

    private async Task<CommandResult> WriteRemoteRollbackAsync(CommandRequest r, CancellationToken ct)
    {
        var id = GetArg(r, "version") ?? GetArg(r, "id") ?? GetArg(r, "target");
        if (string.IsNullOrWhiteSpace(id)) return Fail(ExitCodes.Validation, "缺少 --version <远程版本 ID>");
        if (!IsRemoteCommitId(id)) return Fail(ExitCodes.Validation, "远程版本 ID 必须是 64 位 SHA-256 提交 ID");
        if (!r.Apply) return Preview(new { action = "publish remote rollback version", version = id.Trim() });

        var service = ResolveRemoteSyncService();
        var page = await TryInvokeAsync(service, "GetVersionsAsync", new object?[] { 0, 1 }, ct).ConfigureAwait(false) as RemoteVersionPage;
        if (page is null)
            return Fail(ExitCodes.IpcUnavailable, "Remote 服务未提供版本历史接口；请升级 Remote 模块或使用本机快照回滚。");
        if (!page.Ok) return Fail(ExitCodes.Validation, page.Message);
        if (string.IsNullOrWhiteSpace(page.Device) || !IsRemoteCommitId(page.Head))
            return Fail(ExitCodes.IpcUnavailable, "远程历史响应缺少 device/head，无法执行乐观并发回滚");
        var expectedHead = page.Head!;

        var result = await TryInvokeAsync(service, "RollbackVersionAsync", new object?[]
        {
            new RemoteRollbackRequest
            {
                Device = page.Device,
                TargetVersion = id.Trim(),
                ExpectedHead = expectedHead,
                Confirm = true
            }
        }, ct).ConfigureAwait(false) as RemoteRollbackResult;
        if (result is null)
            return Fail(ExitCodes.IpcUnavailable, "Remote 服务未提供版本回滚接口；请升级 Remote 模块或使用本机快照回滚。");
        if (!result.Ok) return Fail(ExitCodes.Validation, result.Message);

        return Ok(new
        {
            rolledBack = true,
            version = result.Version,
            commitId = result.CommitId,
            head = result.Head,
            message = result.Message,
            note = "服务端已发布回滚版本；本机需再执行同步。"
        });
    }

    private async Task<object> ReadRemoteVersionSummaryAsync(CancellationToken ct)
    {
        var status = ReadRemoteStatusElement();
        var service = ResolveRemoteSyncService();
        var page = await TryInvokeAsync(service, "GetVersionsAsync", new object?[] { 0, MaxVersionEntries }, ct).ConfigureAwait(false) as RemoteVersionPage;
        var historyAvailable = page is not null;

        return new
        {
            available = service is not null,
            version = GetJsonString(status, "ConfigurationVersion", "LastVersion", "version"),
            etag = GetJsonString(status, "ConfigurationETag", "LastETag", "etag"),
            head = page?.Head ?? GetJsonString(status, "ConfigurationHead", "HeadHash", "head"),
            device = page?.Device,
            enabled = GetJsonBool(status, "Enabled", "enabled"),
            canSync = GetJsonBool(status, "CanSync", "canSync"),
            busy = GetJsonBool(status, "Busy", "busy"),
            lastOk = GetJsonBool(status, "LastOk", "lastOk"),
            lastRunAt = GetJsonValue(status, "LastSuccessfulSyncAt", "LastRunAt", "lastRunAt"),
            lastUploadAt = GetJsonValue(status, "LastSuccessfulUploadAt", "LastUploadAt", "lastUploadAt"),
            localDirty = GetJsonBool(status, "LocalDirty", "localDirty"),
            lastConflict = GetJsonString(status, "LastConflict", "lastConflict"),
            historyAvailable,
            historyMessage = page?.Message ?? "",
            versions = historyAvailable && page!.Ok ? page.Items : Array.Empty<RemoteVersionEntry>()
        };
    }

    private object? ResolveRemoteSyncService()
        => TryResolveInterface("ClassExland.Features.Remote.IRemoteSyncService");

    private JsonElement? ReadRemoteStatusElement()
    {
        var service = ResolveRemoteSyncService();
        var status = service?.GetType().GetProperty("Status", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.GetValue(service);
        if (status is null) return null;
        try { return BridgeRedaction.Sanitize(status); }
        catch { return null; }
    }

    private IReadOnlyList<object> ListLocalVersions()
    {
        var result = new List<object>();
        var dir = _paths.BackupDirectory;
        if (!Directory.Exists(dir)) return result;

        foreach (var path in Directory.EnumerateFiles(dir, "full-*.zip").OrderByDescending(File.GetLastWriteTimeUtc))
        {
            result.Add(new
            {
                id = Path.GetFileName(path),
                kind = "full-snapshot",
                createdAt = File.GetLastWriteTimeUtc(path),
                size = new FileInfo(path).Length,
                fileCount = CountSafeZipEntries(path)
            });
            if (result.Count >= MaxVersionEntries) return result;
        }

        var changes = Path.Combine(dir, "changes");
        if (Directory.Exists(changes))
        {
            foreach (var path in Directory.EnumerateDirectories(changes).OrderByDescending(Directory.GetLastWriteTimeUtc))
            {
                var files = SafeVersionFiles().Where(f => File.Exists(Path.Combine(path, f))).ToArray();
                if (files.Length == 0) continue;
                result.Add(new
                {
                    id = "changes/" + Path.GetFileName(path),
                    kind = "change-snapshot",
                    createdAt = Directory.GetLastWriteTimeUtc(path),
                    size = files.Sum(f => new FileInfo(Path.Combine(path, f)).Length),
                    fileCount = files.Length
                });
                if (result.Count >= MaxVersionEntries) return result;
            }
        }
        return result;
    }

    private Dictionary<string, string>? ReadLocalVersion(string id, out string? error)
    {
        error = null;
        var root = Path.GetFullPath(_paths.BackupDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        id = id.Trim();
        string? path = null;
        var isZip = false;

        if (id.StartsWith("full-", StringComparison.OrdinalIgnoreCase) && id.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
            id.IndexOfAny(new[] { '/', '\\' }) < 0)
        {
            path = Path.Combine(root, id);
            isZip = true;
        }
        else if (id.StartsWith("changes/", StringComparison.Ordinal) && id.Split('/').Length == 2 &&
                 !string.IsNullOrWhiteSpace(id[8..]) && id[8..].IndexOfAny(new[] { '/', '\\' }) < 0)
        {
            path = Path.Combine(root, "changes", id[8..]);
        }

        if (path is null)
        {
            error = "本机快照 ID 必须是 full-*.zip 或 changes/时间戳";
            return null;
        }
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            error = "本机快照路径无效";
            return null;
        }

        try
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            if (isZip)
            {
                if (!File.Exists(full)) { error = "本机快照不存在"; return null; }
                using var zip = ZipFile.OpenRead(full);
                foreach (var file in SafeVersionFiles())
                {
                    var entry = zip.GetEntry(file);
                    if (entry is null) continue;
                    if (entry.Length > MaxSnapshotFileBytes) { error = $"快照文件过大：{file}"; return null; }
                    using var reader = new StreamReader(entry.Open());
                    files[file] = reader.ReadToEnd();
                }
            }
            else
            {
                if (!Directory.Exists(full)) { error = "本机快照不存在"; return null; }
                foreach (var file in SafeVersionFiles())
                {
                    var source = Path.Combine(full, file);
                    if (!File.Exists(source)) continue;
                    if (new FileInfo(source).Length > MaxSnapshotFileBytes) { error = $"快照文件过大：{file}"; return null; }
                    files[file] = File.ReadAllText(source);
                }
            }
            return files;
        }
        catch (Exception ex)
        {
            error = "读取本机快照失败：" + BridgeRedaction.SanitizeText(ex.Message);
            return null;
        }
    }

    private static int CountSafeZipEntries(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.Entries.Count(e => SafeVersionFiles().Contains(e.FullName, StringComparer.Ordinal));
        }
        catch { return 0; }
    }

    private string ComputeLocalFingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in SafeVersionFiles())
        {
            var raw = _store.ReadRaw(file);
            if (raw is null) continue;
            hash.AppendData(Encoding.UTF8.GetBytes(file));
            hash.AppendData(new byte[] { 0 });
            hash.AppendData(Encoding.UTF8.GetBytes(raw));
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static bool IsRemoteCommitId(string? id)
        => id is { Length: 64 } && id.All(Uri.IsHexDigit);

    private static JsonElement? FindJsonProperty(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
            if (element.TryGetProperty(name, out var value)) return value;
        foreach (var property in element.EnumerateObject())
            if (names.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) return property.Value;
        return null;
    }

    private static string? GetJsonString(JsonElement? element, params string[] names)
        => FindJsonProperty(element ?? default, names) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool? GetJsonBool(JsonElement? element, params string[] names)
        => FindJsonProperty(element ?? default, names)?.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };

    private static JsonElement? GetJsonValue(JsonElement? element, params string[] names)
        => FindJsonProperty(element ?? default, names)?.Clone();
}
