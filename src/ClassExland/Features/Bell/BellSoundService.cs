using ClassExland.Contracts;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.Bell;

/// <summary>
/// 预备铃提示音的路径解析。独立成纯函数，不依赖宿主类型，便于单元测试。
/// </summary>
public static class PreNoticeSoundPathResolver
{
    /// <summary>
    /// 开关关闭或路径为空时返回 null（表示不解析也不播放）；
    /// 绝对路径原样返回，相对路径拼到插件配置目录下。
    /// </summary>
    public static string? Resolve(bool enabled, string? configuredPath, string configDirectory)
    {
        if (!enabled) return null;

        var path = configuredPath?.Trim();
        if (string.IsNullOrEmpty(path)) return null;
        if (BuiltInBellSounds.TryParse(path, out _)) return path;

        // 配置里允许写正斜杠（跨平台编辑友好），但返回给文件 API 的路径要按当前平台规范化。
        if (Path.IsPathRooted(path)) return Path.GetFullPath(path);
        var combined = Path.Combine(configDirectory, path.Replace('/', Path.DirectorySeparatorChar));
        return Path.GetFullPath(combined);
    }
}

/// <summary>
/// 预备铃文件路径解析：绝对路径原样返回，相对路径按插件配置目录拼接。
/// 与提示音共用同一套规则，部署时不用为 19/20 各写一份绝对路径。
/// </summary>
public static class BellSoundPathResolver
{
    public static string? Resolve(string? configuredPath, string configDirectory)
    {
        var path = configuredPath?.Trim();
        if (string.IsNullOrEmpty(path)) return null;
        if (BuiltInBellSounds.TryParse(path, out _)) return path;
        if (Path.IsPathRooted(path)) return Path.GetFullPath(path);
        var combined = Path.Combine(configDirectory, path.Replace('/', Path.DirectorySeparatorChar));
        return Path.GetFullPath(combined);
    }
}

/// <summary>
/// 随机铃声选曲：纯函数，候选池为空时退化为全部内置铃声。
/// 关闭时返回 null，调用方继续用配置的固定路径。
/// </summary>
public static class BellSoundRandomizer
{
    public static IReadOnlyList<string> AllBuiltInPaths { get; } =
        BuiltInBellSounds.All.Select(sound => BuiltInBellSounds.GetPath(sound.Name)).ToArray();

    public static string? Pick(bool enabled, IReadOnlyList<string>? pool, Random? random = null)
    {
        if (!enabled) return null;
        var candidates = (pool ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0) candidates = AllBuiltInPaths.ToArray();
        return candidates[(random ?? Random.Shared).Next(candidates.Length)];
    }
}

/// <summary>
/// 预备铃声音：完全走宿主 IAudioService，不自带任何音频解码逻辑。
/// 宿主未提供音频服务或配置缺失时静默降级为无声音，绝不抛异常导致插件被禁用。
/// </summary>
public sealed class BellSoundService
{
    private readonly BellSettings _settings;
    private readonly IPluginPaths _paths;
    private readonly ILogger<BellSoundService> _logger;
    private readonly IAudioService? _audio;
    private readonly Random _random = new();
    private bool _warnedMissingService;

    public BellSoundService(BellSettings settings, IPluginPaths paths, ILogger<BellSoundService> logger)
    {
        _settings = settings;
        _paths = paths;
        _logger = logger;
        try
        {
            // IAppHost.GetService 取不到会抛异常，必须用 TryGetService。
            _audio = IAppHost.TryGetService<IAudioService>();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "获取宿主音频服务失败，预备铃将以静音方式工作。");
            _audio = null;
        }
    }

    /// <summary>到点播放预备铃。</summary>
    public void PlayBell()
    {
        try
        {
            if (!_settings.EnableBellSound) return;
            PlayCurrent();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "播放预备铃失败，已忽略。");
        }
    }

    /// <summary>设置页试听。</summary>
    public void PlayTest()
    {
        try
        {
            PlayCurrent();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "试听预备铃失败，已忽略。");
        }
    }

    /// <summary>最近一次实际播放的预备铃前提示音曲名（供小预备铃横幅显示「正在播放：…」）。</summary>
    public string? LastPreNoticeSong { get; private set; }

    /// <summary>
    /// 预备铃前 60 秒（PreClassNotice）的独立提示音。
    /// 开关关闭、路径为空、文件不存在或宿主无音频服务时静默返回，绝不抛异常。
    /// </summary>
    public void PlayPreNotice()
    {
        try
        {
            LastPreNoticeSong = null;
            if (!_settings.PreNoticeSoundEnabled) return;
            var configured = BellSoundRandomizer.Pick(
                _settings.RandomBellSoundEnabled, _settings.RandomBellSoundPool, _random)
                ?? _settings.PreNoticeSoundPath;
            if (BuiltInBellSounds.TryParse(configured, out var builtIn))
            {
                LastPreNoticeSong = builtIn.Name;
                PlayEmbedded(builtIn, (float)Math.Clamp(_settings.PreNoticeVolume, 0d, 1d), "预备铃提示音");
                return;
            }

            var path = PreNoticeSoundPathResolver.Resolve(true, configured, _paths.ConfigDirectory);
            if (string.IsNullOrEmpty(path)) return;
            if (!File.Exists(path))
            {
                _logger.LogInformation("未找到预备铃提示音文件：{Path}，跳过播放。", path);
                return;
            }

            LastPreNoticeSong = BuiltInBellSounds.DisplayNameOf(path);
            PlayFile(path, (float)Math.Clamp(_settings.PreNoticeVolume, 0d, 1d), "预备铃提示音");
        }
        catch (Exception ex)
        {
            LastPreNoticeSong = null;
            _logger.LogWarning(ex, "播放预备铃提示音失败，已忽略。");
        }
    }

    /// <summary>
    /// 解析预备铃提示音的实际路径。纯解析逻辑见 <see cref="PreNoticeSoundPathResolver"/>。
    /// 开关关闭或路径为空时返回 null（表示"不解析也不播放"）。
    /// </summary>
    public string? ResolvePreNoticePath() =>
        PreNoticeSoundPathResolver.Resolve(
            _settings.PreNoticeSoundEnabled,
            _settings.PreNoticeSoundPath,
            _paths.ConfigDirectory);

    /// <summary>
    /// 按配置路径播放一段声音（内置铃声库 <c>builtin:名称</c>、相对配置目录路径或绝对路径）。
    /// 供值日提醒等其它模块复用同一个音效库；开关由调用方决定，
    /// 路径为空、文件不存在或宿主无音频服务时静默返回，绝不抛异常。
    /// </summary>
    public void PlayConfigured(string? configuredPath, double volume, string what)
    {
        try
        {
            var path = configuredPath?.Trim();
            if (string.IsNullOrEmpty(path)) return;
            var vol = (float)Math.Clamp(volume, 0d, 1d);
            if (BuiltInBellSounds.TryParse(path, out var builtIn))
            {
                PlayEmbedded(builtIn, vol, what);
                return;
            }

            var resolved = BellSoundPathResolver.Resolve(path, _paths.ConfigDirectory);
            if (string.IsNullOrEmpty(resolved) || !File.Exists(resolved))
            {
                _logger.LogInformation("未找到{What}文件：{Path}，跳过播放。", what, resolved ?? path);
                return;
            }

            PlayFile(resolved, vol, what);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "播放{What}失败，已忽略。", what);
        }
    }

    private void PlayCurrent()
    {
        var configured = BellSoundRandomizer.Pick(
            _settings.RandomBellSoundEnabled, _settings.RandomBellSoundPool, _random)
            ?? _settings.BellSoundPath;
        if (BuiltInBellSounds.TryParse(configured, out var builtIn))
        {
            PlayEmbedded(builtIn, Math.Clamp(_settings.BellVolume, 0f, 1f), "预备铃");
            return;
        }

        var path = BellSoundPathResolver.Resolve(configured, _paths.ConfigDirectory);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _logger.LogInformation("未配置有效的铃声文件，跳过播放。");
            return;
        }

        PlayFile(path, Math.Clamp(_settings.BellVolume, 0f, 1f), "预备铃");
    }

    private void PlayFile(string path, float volume, string what)
    {
        if (_audio == null)
        {
            if (!_warnedMissingService)
            {
                _warnedMissingService = true;
                _logger.LogWarning("宿主未提供 IAudioService，预备铃静音。");
            }
            return;
        }

        var audio = _audio; // 局部变量避免闭包捕获可空字段导致的 CS8602
        _ = Task.Run(async () =>
        {
            try
            {
                await using var stream = File.OpenRead(path);
                await audio.PlayAudioAsync(stream, volume).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "{What}播放失败，已忽略。", what);
            }
        });
    }

    private void PlayEmbedded(BuiltInBellSound sound, float volume, string what)
    {
        if (_audio == null)
        {
            if (!_warnedMissingService)
            {
                _warnedMissingService = true;
                _logger.LogWarning("宿主未提供 IAudioService，预备铃静音。");
            }
            return;
        }

        var audio = _audio;
        _ = Task.Run(async () =>
        {
            try
            {
                await using var stream = BuiltInBellSounds.OpenRead(sound);
                await audio.PlayAudioAsync(stream, volume).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "{What}播放失败，已忽略。", what);
            }
        });
    }
}
