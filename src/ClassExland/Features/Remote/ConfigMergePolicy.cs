using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClassExland.Features.Remote;

/// <summary>单个配置文件的同步决策。</summary>
public enum ConfigMergeDecision
{
    /// <summary>本地与远端一致，无需动作。</summary>
    Noop,
    /// <summary>本地未变、远端变了：应用远端。</summary>
    ApplyRemote,
    /// <summary>远端未变、本地变了：保留本地（稍后作为候选上传）。</summary>
    KeepLocal,
    /// <summary>两边都变，但 JSON 合并成功。</summary>
    Merged,
    /// <summary>两边都变且无法安全合并：保留本地，远端原文存档待人工处理。</summary>
    Conflict,
    /// <summary>远端删除且本地未变：删除本地文件。</summary>
    DeleteLocal
}

public sealed record ConfigMergeResult(
    ConfigMergeDecision Decision,
    string? MergedText,
    IReadOnlyList<string> ConflictPaths,
    string Description)
{
    public bool HasConflicts => Decision == ConfigMergeDecision.Conflict;
    public bool ShouldApply => Decision is ConfigMergeDecision.ApplyRemote
        or ConfigMergeDecision.DeleteLocal or ConfigMergeDecision.Merged;
}

/// <summary>
/// 配置文件的逐文件三方合并。纯函数，不读写磁盘、不依赖宿主，供同步编排与单测共用。
///
/// 核心规则：只有「相对共同祖先真的变了」的内容才允许写入。
/// 两边都变时按 JSON 对象递归合并；数组整体原子替换；同一键两边改成不同值算冲突。
/// 冲突时合并文本保留本地值，远端原文由调用方存档，绝不静默选一边。
/// </summary>
public static class ConfigMergePolicy
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// 决策单个文件。
    /// </summary>
    /// <param name="baseText">上次与远端一致的原文；null 表示没有共同祖先（首次同步/基线丢失）。</param>
    /// <param name="localText">本机当前原文；null 表示文件不存在。</param>
    /// <param name="remoteText">远端当前原文；null 表示远端不存在。</param>
    /// <param name="localKnownUnchanged">没有 base 原文时，是否已知本地相对基线未变（哈希相等）。</param>
    public static ConfigMergeResult Decide(
        string? baseText, string? localText, string? remoteText,
        bool localKnownUnchanged = false, bool remoteKnownUnchanged = false)
    {
        if (Eq(localText, remoteText))
            return new(ConfigMergeDecision.Noop, localText, Array.Empty<string>(), "本地与远端一致");

        if (baseText is not null)
        {
            if (Eq(localText, baseText))
                return remoteText is null
                    ? new(ConfigMergeDecision.DeleteLocal, null, Array.Empty<string>(), "远端已删除，本地未变")
                    : new(ConfigMergeDecision.ApplyRemote, remoteText, Array.Empty<string>(), "远端更新，本地未变");
            if (Eq(remoteText, baseText))
                return new(ConfigMergeDecision.KeepLocal, localText, Array.Empty<string>(), "本地更新，远端未变");
        }
        else if (remoteKnownUnchanged)
        {
            // 基线内容丢了但哈希还在：远端与上次应用一致，只有本地变了 → 保留本地。
            return new(ConfigMergeDecision.KeepLocal, localText, Array.Empty<string>(), "远端与基线一致，本地有改动");
        }
        else if (localKnownUnchanged)
        {
            // 基线内容丢了但哈希还在：本地未变，可以安全采用远端。
            return remoteText is null
                ? new(ConfigMergeDecision.DeleteLocal, null, Array.Empty<string>(), "远端删除，本地相对基线未变")
                : new(ConfigMergeDecision.ApplyRemote, remoteText, Array.Empty<string>(), "远端更新，本地相对基线未变");
        }

        // 两边都变（或没有共同祖先）：尝试 JSON 三方合并。
        if (baseText is not null && localText is not null && remoteText is not null)
            return MergeJson(baseText, localText, remoteText);

        return new(ConfigMergeDecision.Conflict, localText, Array.Empty<string>(),
            "两边都改且缺少可用的共同祖先，保留本地等待人工处理");
    }

    /// <summary>JSON 三方合并。任何一方不是 JSON 对象/数组时直接判冲突。</summary>
    public static ConfigMergeResult MergeJson(string baseText, string localText, string remoteText)
    {
        JsonNode? baseNode, localNode, remoteNode;
        try
        {
            baseNode = JsonNode.Parse(baseText);
            localNode = JsonNode.Parse(localText);
            remoteNode = JsonNode.Parse(remoteText);
        }
        catch (JsonException)
        {
            return new(ConfigMergeDecision.Conflict, localText, Array.Empty<string>(),
                "配置不是合法 JSON，无法合并，保留本地");
        }

        var conflicts = new List<string>();
        var merged = MergeNode(baseNode, localNode, remoteNode, "$", conflicts);
        var text = merged?.ToJsonString(WriteOptions) ?? "";
        var decision = conflicts.Count > 0 ? ConfigMergeDecision.Conflict : ConfigMergeDecision.Merged;
        var description = conflicts.Count > 0
            ? $"合并冲突 {conflicts.Count} 处：{string.Join("、", conflicts.Take(5))}"
            : "两边改动已合并";
        return new(decision, text, conflicts, description);
    }

    /// <summary>递归合并：对象按 key，数组/标量整体比较。</summary>
    private static JsonNode? MergeNode(JsonNode? baseNode, JsonNode? localNode, JsonNode? remoteNode,
        string path, List<string> conflicts)
    {
        if (NodeEquals(localNode, remoteNode)) return localNode?.DeepClone();
        if (NodeEquals(localNode, baseNode)) return remoteNode?.DeepClone();
        if (NodeEquals(remoteNode, baseNode)) return localNode?.DeepClone();

        if (baseNode is JsonObject baseObj && localNode is JsonObject localObj && remoteNode is JsonObject remoteObj)
        {
            var result = new JsonObject();
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var key in baseObj.Select(p => p.Key)) keys.Add(key);
            foreach (var key in localObj.Select(p => p.Key)) keys.Add(key);
            foreach (var key in remoteObj.Select(p => p.Key)) keys.Add(key);

            foreach (var key in keys)
            {
                var child = MergeNode(
                    Get(baseObj, key), Get(localObj, key), Get(remoteObj, key),
                    path + "." + key, conflicts);
                if (child is not null) result[key] = child;
            }
            return result;
        }

        // 数组、标量、类型变化：两边都改且不同 → 冲突，合并文本保留本地。
        if (localNode is null && remoteNode is not null)
        {
            // 本地删除、远端修改：冲突；保留删除状态，由调用方存档远端。
            conflicts.Add(path + "（本地已删除，远端已修改）");
            return null;
        }
        if (localNode is not null && remoteNode is null)
        {
            conflicts.Add(path + "（远端已删除，本地已修改）");
            return localNode.DeepClone();
        }

        conflicts.Add(path);
        return localNode?.DeepClone();
    }

    private static JsonNode? Get(JsonObject obj, string key)
        => obj.TryGetPropertyValue(key, out var node) ? node : null;

    private static bool NodeEquals(JsonNode? a, JsonNode? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return JsonNode.DeepEquals(a, b);
    }

    private static bool Eq(string? a, string? b)
        => string.Equals(a, b, StringComparison.Ordinal);
}
