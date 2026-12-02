using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClassExland.Features.Bell;

/// <summary>
/// Windows 下阻止系统自动睡眠（只防睡眠、不防熄屏）。
/// 用专用后台线程持有 ES_SYSTEM_REQUIRED：SetThreadExecutionState 按线程生效，
/// 放在宿主主线程上会被别处的 ES_CONTINUOUS 覆盖或随线程退出失效。
/// 每 30 秒续一次，线程退出前复位；所有异常吞掉，绝不冒泡到宿主。
/// </summary>
public sealed class KeepAwakeService : IHostedService, IDisposable
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private static readonly TimeSpan PulseInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(2);

    private readonly BellSettings _settings;
    private readonly ILogger<KeepAwakeService> _logger;
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private bool _loggedSuccess;
    private bool _loggedFailure;

    public KeepAwakeService(BellSettings settings, ILogger<KeepAwakeService> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return Task.CompletedTask;
            if (!_settings.EnableBell || !_settings.KeepAwake) return Task.CompletedTask;

            lock (_gate)
            {
                if (_thread is not null) return Task.CompletedTask;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _thread = new Thread(() => Run(token))
                {
                    IsBackground = true,
                    Name = "ClassExland.KeepAwake"
                };
                _thread.Start();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "启动防休眠线程失败，已忽略。");
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        StopThread();
        return Task.CompletedTask;
    }

    public void Dispose() => StopThread();

    private void StopThread()
    {
        Thread? thread;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            thread = _thread;
            cts = _cts;
            _thread = null;
            _cts = null;
        }
        if (thread is null && cts is null) return;

        try
        {
            cts?.Cancel();
            thread?.Join(JoinTimeout);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "停止防休眠线程失败，已忽略。");
        }
        finally
        {
            try { cts?.Dispose(); } catch { /* 关闭阶段忽略 */ }
        }
    }

    private void Run(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                KeepSystemAwake();
                try
                {
                    if (token.WaitHandle.WaitOne(PulseInterval)) break;
                }
                catch
                {
                    // 取消令牌句柄被释放等极端情况：退化为轮询，绝不能冒泡。
                    if (token.IsCancellationRequested) break;
                    Thread.Sleep(PulseInterval);
                }
            }
        }
        catch
        {
            // 防休眠线程的任何异常都吞掉。
        }
        finally
        {
            ReleaseKeepAwake();
        }
    }

    private void KeepSystemAwake()
    {
        try
        {
            // 只防系统睡眠，不阻止熄屏（不带 ES_DISPLAY_REQUIRED）。
            var ok = SetThreadExecutionState(EsContinuous | EsSystemRequired) != 0;
            if (ok)
            {
                if (_loggedSuccess) return;
                _loggedSuccess = true;
                _logger.LogInformation("已启用防休眠：插件运行期间阻止系统自动睡眠。");
            }
            else
            {
                if (_loggedFailure) return;
                _loggedFailure = true;
                _logger.LogWarning("防休眠调用失败（SetThreadExecutionState 返回 0），将每 30 秒重试。");
            }
        }
        catch
        {
            // 忽略：防休眠是尽力而为，不能影响铃声主流程。
        }
    }

    private void ReleaseKeepAwake()
    {
        try
        {
            SetThreadExecutionState(EsContinuous);
        }
        catch
        {
            // 关闭阶段忽略。
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
