using System.Security.Cryptography;
using System.Text;
using ClassExland.Contracts;

namespace ClassExland.Features.Remote;

/// <summary>
/// 本地配置快照的指纹与原文读取。只处理服务端白名单里的七个插件配置，
/// 以及纳入同步的核心配置（Settings.json / Profiles / ComponentLayouts）。
/// 绝不碰 remote.json / remote-state.json / remote.disabled / bridge.json 等同步自身文件。
///
/// 指纹 key 分区：插件配置用单层文件名；核心配置用 <c>core:</c> 前缀
/// （core:Settings.json / core:profiles/YBH.json / core:layouts/Default.json），
/// 避免与插件配置同名文件互相污染（如 Default.json）。
///
/// 指纹作用域：<see cref="HashAll"/> 必须与上传范围一致。上传侧在
/// <c>EnableCoreConfigSync=false</c> 时根本不收集核心配置（见 RemoteSyncModule.Upload.cs 的 coreFiles），
/// 指纹侧若仍把 core:* 算进去，宿主每次写 Settings.json 都会把本机判成「本地变脏」，
/// 于是轮询每分钟上传一份内容没变的候选（1.0.0.44 现场：19 班待审队列 32 分钟堆了 8 条）。
/// </summary>
public static class RemoteLocalSnapshot
{
    /// <summary>插件配置白名单：七个单层文件名。</summary>
    public static readonly string[] FileNames =
    {
        ConfigFiles.Bell, ConfigFiles.Duty, ConfigFiles.Activity, ConfigFiles.Layout,
        "bell-options.json", "activity-options.json", ConfigFiles.Lucky
    };

    /// <summary>核心配置指纹的命名空间前缀，也是作用域裁剪的判据。</summary>
    public const string CoreKeyPrefix = "core:";

    public const string CoreSettingsKey = CoreKeyPrefix + "Settings.json";
    public const string CoreProfilesPrefix = CoreKeyPrefix + "profiles/";
    public const string CoreLayoutsPrefix = CoreKeyPrefix + "layouts/";

    public static readonly string[] CoreProfileFileNames = { "YBH.json" };
    public static readonly string[] CoreLayoutFileNames = { "Default.json", "offclass.json", "dinnerbreak.json", "dinnerbreak-countdown.json" };

    /// <summary>该指纹键是否属于核心配置命名空间。</summary>
    public static bool IsCoreKey(string key) => key.StartsWith(CoreKeyPrefix, StringComparison.Ordinal);

    /// <summary>
    /// 核心配置原文与本地哈希（哈希 = 文件字节的 SHA-256，与 baseHash 语义一致）。
    /// </summary>
    public sealed record CoreFileData(string Text, string Hash);

    /// <summary>
    /// 按核心开关生成当前指纹。includeCore 必须与上传侧收集 core 的条件同源
    /// （<c>cfg.EnableCoreConfigSync</c>），否则指纹集合与上传集合不一致会造成长期假脏。
    /// 不给默认值：调用点必须显式说明本次作用域。
    /// </summary>
    public static Dictionary<string, string> HashAll(IPluginPaths paths, bool includeCore)
    {
        var result = HashDirectory(paths.ConfigDirectory);
        if (!includeCore) return result;
        var dataDirectory = new CorePaths(paths).DataDirectory;
        if (!string.IsNullOrEmpty(dataDirectory))
            foreach (var pair in HashCore(dataDirectory)) result[pair.Key] = pair.Value;
        return result;
    }

    /// <summary>
    /// 把一份历史指纹裁剪到当前作用域：includeCore=false 时剔除全部 core:* 键。
    /// 读到的基线（remote-state.json 的 LocalHashes）先过这里再比较，
    /// 旧版本残留的核心键就不会被 <see cref="HasChanges"/> 当成「4 个文件被删除」，
    /// 升级后的首次轮询也就不会为此上传一份内容没变的候选。
    /// </summary>
    public static Dictionary<string, string> Restrict(IReadOnlyDictionary<string, string> hashes,
        bool includeCore)
    {
        if (includeCore) return new Dictionary<string, string>(hashes, StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in hashes)
            if (!IsCoreKey(pair.Key)) result[pair.Key] = pair.Value;
        return result;
    }

    /// <summary>当前作用域下的指纹与基线是否有差异（基线先按作用域裁剪）。</summary>
    public static bool IsDirtyInScope(IReadOnlyDictionary<string, string> baseline,
                                      IReadOnlyDictionary<string, string> current,
                                      bool includeCore)
        => HasChanges(Restrict(baseline, includeCore), current);

    public static Dictionary<string, string> HashDirectory(string configDirectory)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in FileNames)
        {
            var path = Path.Combine(configDirectory, name);
            if (!File.Exists(path)) continue;
            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                result[name] = RemoteFingerprint.Hash(name, text);
            }
            catch
            {
                // 单个文件读失败不影响其余文件；这次就不把它算作变更。
            }
        }
        return result;
    }

    /// <summary>核心配置的指纹，key 带命名空间前缀，与上传/清单的 baseHash 同源。</summary>
    public static Dictionary<string, string> HashCore(string dataDirectory)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in ReadCore(dataDirectory)) result[pair.Key] = pair.Value.Hash;
        return result;
    }

    /// <summary>核心配置原文与哈希，供上传的 core 字段使用；文件不存在则不纳入。</summary>
    public static Dictionary<string, CoreFileData> ReadCore(string dataDirectory)
    {
        var result = new Dictionary<string, CoreFileData>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(dataDirectory)) return result;

        AddCoreFile(result, CoreSettingsKey, Path.Combine(dataDirectory, "Settings.json"));
        foreach (var name in CoreProfileFileNames)
            AddCoreFile(result, CoreProfilesPrefix + name, Path.Combine(dataDirectory, "Profiles", name));
        foreach (var name in CoreLayoutFileNames)
            AddCoreFile(result, CoreLayoutsPrefix + name,
                Path.Combine(dataDirectory, "Config", "ComponentLayouts", name));
        return result;
    }

    /// <summary>
    /// 快照涉及的本地路径，用于本地脏时的即时备份。备份是本地安全网，范围与指纹作用域无关，
    /// 调用方传 includeCore=true 保持全量；指纹计算走 <see cref="FingerprintStamp"/>。
    /// </summary>
    public static IReadOnlyList<string> AllLocalPaths(IPluginPaths paths, bool includeCore)
    {
        var list = FileNames.Select(paths.Get).ToList();
        if (!includeCore) return list;
        var dataDirectory = new CorePaths(paths).DataDirectory;
        if (!string.IsNullOrEmpty(dataDirectory))
        {
            list.Add(Path.Combine(dataDirectory, "Settings.json"));
            list.AddRange(CoreProfileFileNames.Select(n => Path.Combine(dataDirectory, "Profiles", n)));
            list.AddRange(CoreLayoutFileNames.Select(n =>
                Path.Combine(dataDirectory, "Config", "ComponentLayouts", n)));
        }
        return list;
    }

    /// <summary>
    /// 指纹输入文件的 (mtime, 长度) 摘要：比逐个读文件算 SHA-256 便宜得多。
    /// 状态组件每 5 秒要在 UI 线程算一次内容指纹（11 个文件），用它判断能否复用上一次结果，
    /// 既不重复读盘，也不会把改过的文件当成没改（mtime 或长度变化即失效）。
    /// </summary>
    public static string FingerprintStamp(IPluginPaths paths, bool includeCore)
    {
        var sb = new StringBuilder();
        foreach (var path in AllLocalPaths(paths, includeCore))
        {
            sb.Append(path).Append('=');
            try
            {
                if (File.Exists(path))
                {
                    var info = new FileInfo(path);
                    sb.Append(info.LastWriteTimeUtc.Ticks).Append(':').Append(info.Length);
                }
            }
            catch
            {
                sb.Append("unreadable");   // 属性读不到就当作变化，宁可多算一次哈希。
            }
            sb.Append(';');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>上传用的原文，保持文件里的大小写与空白原样（PHP 端只做透传）。</summary>
    public static Dictionary<string, string> ReadAll(IPluginPaths paths)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in FileNames)
        {
            var path = Path.Combine(paths.ConfigDirectory, name);
            if (!File.Exists(path)) continue;
            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(text)) result[name] = text;
            }
            catch
            {
                // 同上。
            }
        }
        return result;
    }

    public static string Hash(string text) => RemoteFingerprint.Hash("", text);

    /// <summary>按文件语义规范化后的哈希（与 HashAll/ReadCore 同算法）。</summary>
    public static string Hash(string fileName, string text) => RemoteFingerprint.Hash(fileName, text);

    /// <summary>
    /// 两份 JSON 是否语义相等（忽略空白、转义写法与键顺序）。
    /// 宿主/插件会按各自的序列化器改写同一份配置（如 \u 转义与裸中文互换），
    /// 字节指纹会变但语义没变；同步判定不能用字节差异把这种情况当成「本机有改动」，
    /// 否则每次应用后都会触发「同步后上传本机差异」，在人工发布模式下变成空 diff 的幽灵待审。
    /// 任一方解析失败时退回严格的字节比较。
    /// </summary>
    public static bool SemanticallyEqual(string a, string b) => RemoteFingerprint.Equal("", a, b);

    /// <summary>按文件语义比较：忽略 JSON 格式、GUID 大小写与宿主回写的运行时缓存字段。</summary>
    public static bool SemanticallyEqual(string fileName, string a, string b)
        => RemoteFingerprint.Equal(fileName, a, b);

    /// <summary>
    /// 把整份指纹合成一个短哈希。用于「同内容不重复上传」的节流：
    /// review 模式下上传不会推进服务端版本，轮询每隔一分钟就会再次看到「本地脏」，
    /// 没有这个节流就会反复 POST 同样的内容。
    /// </summary>
    public static string CombineHash(IReadOnlyDictionary<string, string> hashes)
    {
        var sb = new StringBuilder(hashes.Count * 80);
        foreach (var key in hashes.Keys.OrderBy(k => k, StringComparer.Ordinal))
            sb.Append(key).Append('=').Append(hashes[key]).Append(';');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static void AddCoreFile(Dictionary<string, CoreFileData> result, string key, string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var text = Encoding.UTF8.GetString(bytes);
            if (string.IsNullOrWhiteSpace(text)) return;
            // 1.1.0.4：哈希改成语义规范化哈希，不再随宿主重写格式/缓存字段漂移。
            result[key] = new CoreFileData(text, RemoteFingerprint.Hash(key, text));
        }
        catch
        {
            // 单个文件读失败跳过，不影响其余核心配置。
        }
    }

    /// <summary>两份指纹是否有差异（新增、删除、内容变化都算）。</summary>
    public static bool HasChanges(IReadOnlyDictionary<string, string> baseline,
                                  IReadOnlyDictionary<string, string> current)
    {
        if (baseline.Count != current.Count) return true;
        foreach (var pair in current)
        {
            if (!baseline.TryGetValue(pair.Key, out var old) ||
                !string.Equals(old, pair.Value, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 本地是否相对「上次同步基线」变脏。没有基线时视为干净，避免首次安装/升级后
    /// 因为还不知道基线而永远拒绝下发服务端版本。
    /// </summary>
    public static bool IsLocalDirty(IReadOnlyDictionary<string, string> baseline,
                                    IReadOnlyDictionary<string, string> current)
        => baseline.Count > 0 && HasChanges(baseline, current);

    /// <summary>给人看的变更摘要：新增 / 修改 / 删除。</summary>
    public static string DescribeChanges(IReadOnlyDictionary<string, string> baseline,
                                         IReadOnlyDictionary<string, string> current)
    {
        var parts = new List<string>();
        foreach (var pair in current)
        {
            if (!baseline.ContainsKey(pair.Key)) parts.Add(pair.Key + " 新增");
            else if (!string.Equals(baseline[pair.Key], pair.Value, StringComparison.Ordinal))
                parts.Add(pair.Key + " 修改");
        }
        foreach (var key in baseline.Keys)
            if (!current.ContainsKey(key)) parts.Add(key + " 删除");
        return parts.Count == 0 ? "无变化" : string.Join("、", parts);
    }
}
