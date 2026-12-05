using System.Reflection;
using ClassIsland.Shared.Helpers;
using HarmonyLib;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClassExland.Infra;

public sealed class HostConfigWriteGuard : IHostedService
{
    private const string HarmonyId = "yibianhui.classexland.host.configwrite";
    private static ILogger<HostConfigWriteGuard>? _staticLogger;

    private readonly ILogger<HostConfigWriteGuard> _logger;
    private Harmony? _harmony;
    private MethodInfo? _target;
    private bool _patched;

    public HostConfigWriteGuard(ILogger<HostConfigWriteGuard> logger)
    {
        _logger = logger;
        _staticLogger = logger;
    }

    public static bool IsPatched { get; private set; }
    public static bool LastPatchFailed { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_patched) return Task.CompletedTask;

        try
        {
            _target = typeof(ConfigureFileHelper).GetMethod(
                "WriteAllTextSafe",
                BindingFlags.Static | BindingFlags.NonPublic);
            var prefix = typeof(HostConfigWriteGuard).GetMethod(
                nameof(ReplaceWriteAllTextSafe),
                BindingFlags.Static | BindingFlags.NonPublic);

            if (_target == null || prefix == null)
            {
                LastPatchFailed = true;
                _logger.LogWarning("未找到宿主配置写入方法，Settings.json 并发写入保护未启用。");
                return Task.CompletedTask;
            }

            _harmony = new Harmony(HarmonyId);
            _harmony.Patch(_target, prefix: new HarmonyMethod(prefix));
            _patched = true;
            IsPatched = true;
            LastPatchFailed = false;
            _logger.LogInformation("宿主配置写入保护已启用。");
        }
        catch (Exception ex)
        {
            LastPatchFailed = true;
            IsPatched = false;
            _logger.LogWarning(ex, "宿主配置写入保护启用失败，将保留宿主原始写入行为。");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_patched && _harmony != null && _target != null)
            {
                _harmony.Unpatch(_target, HarmonyPatchType.Prefix, HarmonyId);
                _harmony.UnpatchAll(HarmonyId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "撤销宿主配置写入保护时出现异常，已忽略。");
        }
        finally
        {
            _patched = false;
            IsPatched = false;
        }

        return Task.CompletedTask;
    }

    private static bool ReplaceWriteAllTextSafe(string path, string content)
    {
        try
        {
            SafeConfigFileWriter.WriteAllText(path, content);
            return false;
        }
        catch (Exception ex)
        {
            _staticLogger?.LogError(ex, "安全写入宿主配置失败，将尝试宿主原始写入。");
            return true;
        }
    }
}
