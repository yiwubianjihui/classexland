using ClassExland.Contracts;
using ClassExland.Features.Remote;

namespace ClassExland.Features.Bridge;

/// <summary>
/// 高级控制命令（默认关闭）：仅当本机 remote.json 的 <c>EnableAdvancedControl=true</c> 时可用。
/// <c>advanced.exec</c> 执行任意 PowerShell 脚本；<c>elevate=never|auto|always</c> 控制是否请求
/// Windows 管理员权限（UAC）。命令本身同时属于写命令与高危命令，必须 apply=true 且 confirm=yes。
/// </summary>
public sealed partial class CommandDispatcher
{
    private const int MaxAdvancedScriptChars = 64 * 1024;

    private bool AdvancedControlEnabled()
    {
        try
        {
            var store = _sp.GetService(typeof(RemoteConfigStore)) as RemoteConfigStore;
            return store is not null && store.Load().EnableAdvancedControl;
        }
        catch
        {
            return false;
        }
    }

    private async Task<CommandResult> WriteAdvancedExecAsync(CommandRequest r, CancellationToken ct)
    {
        var script = GetArg(r, "script") ?? "";
        if (string.IsNullOrWhiteSpace(script))
            return Fail(ExitCodes.Validation, "缺少 script 参数（要执行的 PowerShell 脚本）。");
        if (script.Length > MaxAdvancedScriptChars)
            return Fail(ExitCodes.Validation, $"script 过长（上限 {MaxAdvancedScriptChars} 字符）。");

        var elevate = (GetArg(r, "elevate") ?? "never").Trim().ToLowerInvariant();
        if (elevate is not ("never" or "auto" or "always"))
            return Fail(ExitCodes.Validation, "elevate 只能是 never / auto / always。");

        var timeout = Math.Clamp(GetArgInt(r, "timeout", 60), 1, 600);
        var cwd = (GetArg(r, "cwd") ?? "").Trim();
        if (cwd.Length > 0 && !Directory.Exists(cwd))
            return Fail(ExitCodes.Validation, $"工作目录不存在：{cwd}");

        var alreadyAdmin = AdvancedScriptRunner.IsProcessElevated();
        if (!r.Apply)
        {
            var previewScript = script.Length <= 240 ? script : script[..240] + "…";
            return Preview(new
            {
                action = "advanced.exec",
                elevate,
                alreadyAdmin,
                willRequestUac = elevate == "always" || (elevate == "auto" && !alreadyAdmin),
                timeoutSeconds = timeout,
                cwd,
                scriptChars = script.Length,
                scriptPreview = previewScript
            }, "预览：将执行 PowerShell 脚本（需 --yes --confirm yes 生效）");
        }

        var res = await AdvancedScriptRunner.RunAsync(script, elevate, timeout, cwd, ct).ConfigureAwait(false);
        var data = new
        {
            exitCode = res.ExitCode,
            elevated = res.Elevated,
            timedOut = res.TimedOut,
            canceled = res.Canceled,
            stdout = res.StdOut,
            stderr = res.StdErr
        };
        return res.Ok
            ? Ok(data, res.Message)
            : Fail(res.Canceled ? ExitCodes.Security : ExitCodes.Validation, res.Message, data);
    }
}
