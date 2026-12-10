using System.Text.RegularExpressions;
using ClassExland.Contracts;
using ClassExland.Features.Update;

namespace ClassExland.Features.Bridge;

public sealed partial class CommandDispatcher
{
    private static readonly Regex PluginUpdateFilePath = new(
        @"(?:[A-Za-z]:[\\/]|\\\\)[^\s""'<>]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PluginVersionValue = new(
        @"^\d+(?:\.\d+){1,4}(?:[-+][0-9A-Za-z.-]+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string SanitizePluginUpdateText(string? text)
        => PluginUpdateFilePath.Replace(BridgeRedaction.SanitizeText(text), "[路径已隐藏]");

    private IPluginUpdateService? PluginUpdate => TryService<IPluginUpdateService>();

    private Task<CommandResult> QueryPluginStatusAsync(CommandRequest r, CancellationToken ct)
    {
        try
        {
            var service = PluginUpdate;
            if (service is null)
                return Task.FromResult(Fail(ExitCodes.IpcUnavailable, "插件更新服务不可用（UpdateModule 未注册）"));
            return Task.FromResult(Ok(ProjectPluginUpdateStatus(service.Status), "插件更新状态"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(PluginUpdateFailure("读取插件更新状态失败", ex));
        }
    }

    private async Task<CommandResult> CheckPluginAsync(CommandRequest r, CancellationToken ct)
    {
        // check 是只读命令，即使调用方附带 Apply/DryRun 也绝不下载或应用更新。
        try
        {
            var service = PluginUpdate;
            if (service is null)
                return Fail(ExitCodes.IpcUnavailable, "插件更新服务不可用（UpdateModule 未注册）");

            var result = await service.CheckAsync(ct).ConfigureAwait(false);
            var data = new
            {
                ok = result.Ok,
                updateAvailable = result.UpdateAvailable,
                currentVersion = DisplayPluginUpdateVersion(result.CurrentVersion),
                latestVersion = DisplayPluginUpdateVersion(result.LatestVersion),
                message = DisplayPluginUpdateText(result.Message),
                data = ProjectPluginUpdateStatus(service.Status)
            };
            return result.Ok
                ? Ok(data, DisplayPluginUpdateText(result.Message) ?? "检查完成")
                : Fail(ExitCodes.Validation, DisplayPluginUpdateText(result.Message) ?? "检查插件更新失败", data);
        }
        catch (Exception ex)
        {
            return PluginUpdateFailure("检查插件更新失败", ex);
        }
    }

    private async Task<CommandResult> WritePluginUpdateAsync(CommandRequest r, CancellationToken ct)
    {
        var restart = GetArg(r, "restart") ?? "auto";
        if (!restart.Equals("now", StringComparison.OrdinalIgnoreCase) &&
            !restart.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return Fail(ExitCodes.Validation, "--restart 仅支持 now 或 auto");

        var restartNow = restart.Equals("now", StringComparison.OrdinalIgnoreCase);
        if (!r.Apply)
            return Preview(new { action = "plugin update", apply = false, restart = restartNow ? "now" : "auto" },
                "预览（未下载或应用更新，需 --yes --confirm yes 执行）");

        try
        {
            var service = PluginUpdate;
            if (service is null)
                return Fail(ExitCodes.IpcUnavailable, "插件更新服务不可用（UpdateModule 未注册），未做更改");

            // 已暂存时只补做应用/重启，不重复下载；restart=now 显式绕过安全窗口。
            var result = restartNow && service.Status.Staged
                ? await service.ApplyStagedAsync(true, ct).ConfigureAwait(false)
                : await service.UpdateAsync(true, restartNow, ct).ConfigureAwait(false);
            var status = ProjectPluginUpdateStatus(service.Status);
            var data = new
            {
                ok = result.Ok,
                deferred = result.Deferred,
                stage = result.Stage.ToString(),
                message = DisplayPluginUpdateText(result.Message),
                data = status
            };
            return result.Ok
                ? Ok(data, DisplayPluginUpdateText(result.Message) ??
                    (service.Status.Staged ? "更新已暂存，等待手动应用" : "更新已完成"))
                : Fail(ExitCodes.Validation, DisplayPluginUpdateText(result.Message) ?? "插件更新失败", data);
        }
        catch (Exception ex)
        {
            return PluginUpdateFailure("插件更新失败", ex);
        }
    }

    private static CommandResult PluginUpdateFailure(string prefix, Exception ex)
        => Fail(ExitCodes.Validation, prefix + "：" + SanitizePluginUpdateText(ex.Message),
            new { error = SanitizePluginUpdateText(ex.Message) });

    private static object ProjectPluginUpdateStatus(PluginUpdateStatus status)
        => new
        {
            currentVersion = DisplayPluginUpdateVersion(status.CurrentVersion),
            latestVersion = DisplayPluginUpdateVersion(status.LatestVersion),
            stage = status.Stage.ToString(),
            lastError = DisplayPluginUpdateText(status.LastError),
            restartPending = status.RestartPending,
            staged = status.Staged,
            autoApply = status.AutoApply,
            autoCheck = status.AutoCheck,
            lastCheckedAt = status.LastCheckedAt,
            updatedAt = status.UpdatedAt,
            message = DisplayPluginUpdateText(status.StatusText)
        };

    private static string? DisplayPluginUpdateVersion(string? value)
        => !string.IsNullOrWhiteSpace(value) && PluginVersionValue.IsMatch(value)
            ? value
            : DisplayPluginUpdateText(value);

    private static string? DisplayPluginUpdateText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : SanitizePluginUpdateText(value);
}
