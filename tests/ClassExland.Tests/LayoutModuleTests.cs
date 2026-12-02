using System.Reflection;
using ClassExland.Contracts;
using ClassExland.Features.Layout;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

public class LayoutModuleTests : IDisposable
{
    private const string ClassId = "class:11111111-1111-1111-1111-111111111111|slot:0";
    private const string BreakId = "break:22222222-2222-2222-2222-222222222222|slot:1";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cx-layout-" + Guid.NewGuid().ToString("N"));
    private readonly LayoutConfigStore _store;
    private readonly FakeTimeline _timeline = new();
    private readonly RecordingApplier _applier = new();
    private readonly LayoutModule _module;

    public LayoutModuleTests()
    {
        var paths = new PluginPaths(_root);
        _store = new LayoutConfigStore(paths);
        _store.TrySave(new LayoutConfig
        {
            Targets = new Dictionary<string, LayoutTarget>
            {
                ["数学"] = new() { ComponentConfig = "Math", Anchors = new[] { ClassId } },
                ["晚间食"] = new() { ComponentConfig = "Dinner", Anchors = new[] { BreakId } }
            }
        });
        _module = new LayoutModule(_timeline, _applier, _store, new LayoutLog(paths));
        // 已取消的对账 token 不会启动计时器；StartAsync 仅用于订阅时间轴事件。
        _module.StartAsync(new CancellationToken(canceled: true)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task 手动命名目标_使用显式请求且重复调用幂等()
    {
        await _module.SwitchToAsync("数学");
        await _module.SwitchToAsync(" 数学 ");

        Assert.Equal("数学", _module.CurrentLayout);
        var request = Assert.Single(_applier.Requests);
        Assert.Equal("Math", request.ComponentConfig);
        Assert.Equal("数学", request.Key);
    }

    [Fact]
    public async Task 手动目标_优先于当前自动锚点()
    {
        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        await _module.SwitchToAsync("break");

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Equal("offclass", Assert.Single(_applier.Requests).ComponentConfig);
    }

    [Fact]
    public async Task 预备铃连续事件_使用事件锚点且不被旧课间状态覆盖()
    {
        await _module.SwitchToAsync("break");
        _timeline.SetState(VirtualTimeState.PrepareOnClass, BreakId);

        var moment = new BellMoment(
            DateTimeOffset.Now, BellMomentKind.PrepareBell, "time-key", null, 120)
        {
            StableId = ClassId
        };
        _timeline.RaiseMoment(moment);
        _timeline.RaiseStateChanged(VirtualTimeState.PrepareOnClass);

        Assert.Equal("数学", _module.CurrentLayout);
        Assert.Equal("Math", _applier.Requests[^1].ComponentConfig);
    }

    [Fact]
    public async Task 延迟下课事件到达前_主计时tick不切换布局()
    {
        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        _timeline.RaiseStateChanged(VirtualTimeState.OnClass);
        _applier.Requests.Clear();

        await ReconcileAsync(_module, DateTimeOffset.Now.AddHours(1));

        Assert.Equal("数学", _module.CurrentLayout);
        Assert.Empty(_applier.Requests);

        _timeline.SetState(VirtualTimeState.Breaking, null);
        _timeline.RaiseMoment(new BellMoment(
            DateTimeOffset.Now, BellMomentKind.ClassEnd, "time-key", null, 120)
        {
            StableId = ClassId
        });
        Assert.Equal("break", _module.CurrentLayout);
    }

    [Fact]
    public void ClassEnd到达_立即应用时间规则且不因虚拟状态仍为上课而等待()
    {
        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        _timeline.RaiseStateChanged(VirtualTimeState.OnClass);
        var today = DateTimeOffset.Now.DayOfWeek;
        _store.TrySave(new LayoutConfig
        {
            TimeRules = new()
            {
                new()
                {
                    Name = "当前时间规则",
                    Target = "break",
                    StartTime = TimeOnly.MinValue,
                    EndTime = TimeOnly.MaxValue,
                    DaysOfWeek = new[] { today }
                }
            }
        });
        _applier.Requests.Clear();

        var moment = new BellMoment(
            DateTimeOffset.Now, BellMomentKind.ClassEnd, "time-key", null, 120)
        {
            StableId = ClassId
        };
        _timeline.RaiseMoment(moment);

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Equal("break", Assert.Single(_applier.Requests).Key);
    }

    [Fact]
    public void ClassEnd到达_立即应用当前命名锚点()
    {
        _timeline.SetState(VirtualTimeState.Breaking, BreakId);

        var moment = new BellMoment(
            DateTimeOffset.Now, BellMomentKind.ClassEnd, "time-key", null, 120)
        {
            StableId = ClassId
        };
        _timeline.RaiseMoment(moment);

        Assert.Equal("晚间食", _module.CurrentLayout);
        Assert.Equal("Dinner", Assert.Single(_applier.Requests).ComponentConfig);
    }

    [Fact]
    public void ClassEnd连续事件_立即使用兜底且伴随状态变化不重复应用()
    {
        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        _timeline.RaiseStateChanged(VirtualTimeState.OnClass);
        _applier.Requests.Clear();
        _timeline.SetState(VirtualTimeState.Breaking, null);

        var moment = new BellMoment(
            DateTimeOffset.Now, BellMomentKind.ClassEnd, "time-key", null, 120)
        {
            StableId = ClassId
        };
        _timeline.RaiseMoment(moment);
        _timeline.RaiseStateChanged(VirtualTimeState.Breaking);

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Equal("break", Assert.Single(_applier.Requests).Key);
    }

    [Fact]
    public void ClassEnd到达_禁用自动切换时不应用布局()
    {
        _store.TrySave(new LayoutConfig { Enabled = false });
        _timeline.SetState(VirtualTimeState.Breaking, null);

        var moment = new BellMoment(
            DateTimeOffset.Now, BellMomentKind.ClassEnd, "time-key", null, 120)
        {
            StableId = ClassId
        };
        _timeline.RaiseMoment(moment);

        Assert.Equal("", _module.CurrentLayout);
        Assert.Empty(_applier.Requests);
    }

    [Fact]
    public async Task 自动应用入口_再次检查手动覆盖()
    {
        await _module.SwitchToAsync("break");
        _applier.Requests.Clear();
        var method = typeof(LayoutModule).GetMethod("ApplyResolvedAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(_module, new object?[]
        {
            "class", _store.Load(), false, CancellationToken.None, true, true
        })!;

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Empty(_applier.Requests);
    }

    [Fact]
    public void 自动状态变化_离开锚点后恢复兜底()
    {
        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        _timeline.RaiseStateChanged(VirtualTimeState.OnClass);
        Assert.Equal("数学", _module.CurrentLayout);

        _timeline.SetState(VirtualTimeState.OnClass, "class:33333333-3333-3333-3333-333333333333|slot:2");
        _timeline.RaiseStateChanged(VirtualTimeState.OnClass);
        Assert.Equal("class", _module.CurrentLayout);

        _timeline.SetState(VirtualTimeState.AfterSchool, BreakId);
        _timeline.RaiseStateChanged(VirtualTimeState.AfterSchool);
        Assert.Equal("晚间食", _module.CurrentLayout);

        _timeline.SetState(VirtualTimeState.AfterSchool, null);
        _timeline.RaiseStateChanged(VirtualTimeState.AfterSchool);
        Assert.Equal("break", _module.CurrentLayout);
    }

    [Fact]
    public async Task ReloadAndReapply_即使目标相同也强制应用新配置()
    {
        await _module.SwitchToAsync("数学");
        _store.TrySave(new LayoutConfig
        {
            Targets = new() { ["数学"] = new() { ComponentConfig = "MathV2", Anchors = new[] { ClassId } } }
        });

        await _module.ReloadAndReapplyAsync();

        Assert.Equal("数学", _module.CurrentLayout);
        Assert.Equal(new[] { "Math", "MathV2" }, _applier.Requests.Select(r => r.ComponentConfig));
    }

    [Fact]
    public async Task ReloadAndReapply_当前命名目标被删除时按锚点兜底()
    {
        await _module.SwitchToAsync("数学");
        _store.TrySave(new LayoutConfig());
        _timeline.SetState(VirtualTimeState.Breaking, BreakId);

        await _module.ReloadAndReapplyAsync();

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Equal("break", _applier.Requests[^1].Key);
    }

    [Fact]
    public async Task ReloadAndReapply_禁用自动切换时不应用布局()
    {
        _store.TrySave(new LayoutConfig { Enabled = false });

        await _module.ReloadAndReapplyAsync();

        Assert.Equal("", _module.CurrentLayout);
        Assert.Empty(_applier.Requests);
    }

    [Fact]
    public async Task 启动对账_禁用自动切换时不应用布局()
    {
        _store.TrySave(new LayoutConfig { Enabled = false });
        var method = typeof(LayoutModule).GetMethod("ReconcileAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method.Invoke(_module, new object[] { DateTimeOffset.Now })!;

        Assert.Equal("", _module.CurrentLayout);
        Assert.Empty(_applier.Requests);
    }

    [Fact]
    public async Task ClassEnd自动应用_禁用自动切换时等待旧应用结束再返回()
    {
        await _module.SwitchToAsync("class");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _applier.BeforeApply = request =>
        {
            if (request.Key == "break")
            {
                entered.TrySetResult();
                return release.Task;
            }
            return Task.CompletedTask;
        };

        _timeline.SetState(VirtualTimeState.Breaking, null);
        var moment = new BellMoment(
            DateTimeOffset.Now, BellMomentKind.ClassEnd, "time-key", null, 120)
        {
            StableId = ClassId
        };
        _timeline.RaiseMoment(moment);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        _store.TrySave(new LayoutConfig { Enabled = false });
        var disabling = _module.ReloadAndReapplyAsync();
        Assert.False(disabling.IsCompleted);
        release.SetResult();
        await disabling.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal("class", _module.CurrentLayout);
        Assert.Equal(new[] { "class", "break" }, _applier.Requests.Select(r => r.Key));
    }

    [Fact]
    public async Task 旧应用任务完成_不能覆盖更新的选择()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _applier.BeforeApply = request =>
        {
            if (request.Key == "数学")
            {
                firstEntered.TrySetResult();
                return releaseFirst.Task;
            }
            return Task.CompletedTask;
        };

        var first = _module.SwitchToAsync("数学");
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second = _module.SwitchToAsync("break");
        releaseFirst.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Equal(new[] { "数学", "break" }, _applier.Requests.Select(r => r.Key));
    }

    [Fact]
    public async Task 手动重复选择当前布局_取消仍在执行的旧自动选择()
    {
        await _module.SwitchToAsync("break");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _applier.BeforeApply = request =>
        {
            if (request.Key == "数学")
            {
                entered.TrySetResult();
                return release.Task;
            }
            return Task.CompletedTask;
        };

        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        _timeline.RaiseStateChanged(VirtualTimeState.OnClass);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await _module.SwitchToAsync("break");
        release.SetResult();

        var gate = (SemaphoreSlim)typeof(LayoutModule)
            .GetField("_applyGate", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(_module)!;
        await gate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        gate.Release();

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Equal(new[] { "break", "数学" }, _applier.Requests.Select(r => r.Key));
    }

    [Fact]
    public async Task 预备铃提前对账_使用下一节命名锚点切换上课布局()
    {
        var prepareAt = new DateTimeOffset(2026, 11, 30, 8, 58, 0, TimeSpan.FromHours(8));
        _timeline.SetState(VirtualTimeState.Breaking, BreakId);
        _timeline.NextPrepareBell = new BellMoment(prepareAt, BellMomentKind.PrepareBell, "B", null, 120)
        {
            StableId = ClassId
        };

        await ReconcileAsync(_module, prepareAt.AddSeconds(-61));
        Assert.Equal("晚间食", _module.CurrentLayout);

        await ReconcileAsync(_module, prepareAt.AddSeconds(-30));
        Assert.Equal("数学", _module.CurrentLayout);

        _timeline.SetState(VirtualTimeState.PrepareOnClass, ClassId);
        _timeline.NextPrepareBell = null;
        await ReconcileAsync(_module, prepareAt);
        Assert.Equal("数学", _module.CurrentLayout);
        Assert.Equal("Math", _applier.Requests[^1].ComponentConfig);
    }

    [Fact]
    public async Task SwitchToAsync_应用失败时返回false()
    {
        _applier.Fail = true;

        Assert.False(await _module.SwitchToAsync("class"));
        Assert.Equal("", _module.CurrentLayout);
    }

    [Fact]
    public async Task None对账无结果后_后续重试可应用已加载的课表状态()
    {
        _timeline.SetState(VirtualTimeState.None, null);

        await ReconcileAsync(_module, DateTimeOffset.Now);
        Assert.Equal("", _module.CurrentLayout);
        Assert.Empty(_applier.Requests);

        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        await ReconcileAsync(_module, DateTimeOffset.Now);
        Assert.Equal("数学", _module.CurrentLayout);
        Assert.Equal("Math", Assert.Single(_applier.Requests).ComponentConfig);
    }

    [Fact]
    public async Task 预备铃提前窗口_不覆盖手动目标()
    {
        await _module.SwitchToAsync("break");
        _applier.Requests.Clear();
        var prepareAt = new DateTimeOffset(2026, 11, 30, 8, 58, 0, TimeSpan.FromHours(8));
        _timeline.SetState(VirtualTimeState.Breaking, BreakId);
        _timeline.NextPrepareBell = new BellMoment(prepareAt, BellMomentKind.PrepareBell, "B", null, 120)
        {
            StableId = ClassId
        };

        await ReconcileAsync(_module, prepareAt);

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Empty(_applier.Requests);
    }

    [Fact]
    public async Task 时间规则_到点切换并在结束边界恢复自动()
    {
        _store.TrySave(new LayoutConfig
        {
            Targets = new() { ["数学"] = new() { ComponentConfig = "Math", Anchors = new[] { ClassId } } },
            TimeRules = new()
            {
                new()
                {
                    Name = "晚间食",
                    Target = "数学",
                    StartTime = new TimeOnly(17, 5),
                    EndTime = new TimeOnly(17, 45),
                    DaysOfWeek = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                }
            }
        });
        _timeline.SetState(VirtualTimeState.Breaking, null);
        var monday = new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.FromHours(8));

        await ReconcileAsync(_module, monday.AddHours(17).AddMinutes(5));
        Assert.Equal("数学", _module.CurrentLayout);

        await ReconcileAsync(_module, monday.AddHours(17).AddMinutes(45));
        Assert.Equal("break", _module.CurrentLayout);
    }

    [Fact]
    public async Task 时间规则_不覆盖手动目标()
    {
        _store.TrySave(new LayoutConfig
        {
            TimeRules = new()
            {
                new()
                {
                    Target = "class",
                    StartTime = new TimeOnly(17, 5),
                    EndTime = new TimeOnly(17, 45),
                    DaysOfWeek = new[] { DayOfWeek.Monday }
                }
            }
        });
        await _module.SwitchToAsync("break");

        await ReconcileAsync(_module, new DateTimeOffset(2026, 11, 30, 17, 10, 0, TimeSpan.FromHours(8)));

        Assert.Equal("break", _module.CurrentLayout);
        Assert.Equal("break", Assert.Single(_applier.Requests).Key);
    }

    [Fact]
    public async Task 宿主布局被外部改动_回读发现后强制纠正()
    {
        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        var now = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(8));
        await ReconcileAsync(_module, now);
        Assert.Equal("数学", _module.CurrentLayout);
        Assert.Single(_applier.Requests);

        _applier.Snapshot = new LayoutSnapshot("Other", 1.0, 1.0);
        await ReconcileAsync(_module, now.AddSeconds(6));

        Assert.Equal("数学", _module.CurrentLayout);
        Assert.Equal(2, _applier.Requests.Count);
        Assert.Equal("Math", _applier.Requests[^1].ComponentConfig);
    }

    [Fact]
    public async Task 回读一致或未到回读间隔_不重复应用()
    {
        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        var now = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(8));
        await ReconcileAsync(_module, now);
        Assert.Single(_applier.Requests);

        // 回读与目标一致：只更新时间戳，不写日志也不重复应用。
        _applier.Snapshot = new LayoutSnapshot("Math", 1.0, 1.0);
        await ReconcileAsync(_module, now.AddSeconds(6));
        Assert.Single(_applier.Requests);

        // 距上次回读仅 3 秒：即使宿主状态异常也不回读、不纠正。
        _applier.Snapshot = new LayoutSnapshot("Other", 1.0, 1.0);
        await ReconcileAsync(_module, now.AddSeconds(9));
        Assert.Single(_applier.Requests);

        // 距上次回读已 6 秒：发现不一致后纠正。
        await ReconcileAsync(_module, now.AddSeconds(12));
        Assert.Equal(2, _applier.Requests.Count);
        Assert.Equal("Math", _applier.Requests[^1].ComponentConfig);
    }

    [Fact]
    public async Task VerifyHostState关闭_不回读也不纠正()
    {
        var config = _store.Load();
        config.VerifyHostState = false;
        _store.TrySave(config);
        _timeline.SetState(VirtualTimeState.OnClass, ClassId);
        var now = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(8));
        await ReconcileAsync(_module, now);
        Assert.Single(_applier.Requests);

        _applier.Snapshot = new LayoutSnapshot("Other", 1.0, 1.0);
        await ReconcileAsync(_module, now.AddSeconds(60));

        Assert.Single(_applier.Requests);
    }

    private static Task ReconcileAsync(LayoutModule module, DateTimeOffset now)
    {
        var method = typeof(LayoutModule).GetMethod("ReconcileAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (Task)method.Invoke(module, new object[] { now })!;
    }

    public void Dispose()
    {
        _module.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        try { Directory.Delete(_root, true); } catch { /* 临时目录清理失败不影响测试 */ }
    }

    private sealed class RecordingApplier : ILayoutApplier
    {
        public List<LayoutApplyRequest> Requests { get; } = new();
        public Func<LayoutApplyRequest, Task>? BeforeApply { get; set; }
        public bool Fail { get; set; }
        public LayoutSnapshot? Snapshot { get; set; }

        public LayoutSnapshot? ReadCurrent() => Snapshot;

        public async Task<LayoutApplyResult> ApplyAsync(LayoutApplyRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            if (BeforeApply is not null) await BeforeApply(request).ConfigureAwait(false);
            return Fail ? new(false, "failed") : new(true, "ok");
        }

        public Task<LayoutApplyResult> ApplyAsync(LayoutTargetKind target, LayoutConfig config, CancellationToken ct = default)
            => throw new NotSupportedException("LayoutModule 必须使用显式命名请求");

        public IReadOnlyList<string> GetComponentConfigNames() => Array.Empty<string>();
    }

    private sealed class FakeTimeline : IBellTimeline
    {
        public VirtualTimeState VirtualState { get; private set; }
        public BellMoment? Current { get; private set; }
        public DateTimeOffset? NextBellAt => null;
        public BellMoment? NextPrepareBell { get; set; }
        public IReadOnlyList<TimelineSegment> Segments => Array.Empty<TimelineSegment>();
        public TimelineSegment? CurrentSegment { get; private set; }
        public event EventHandler<BellMoment>? MomentReached;
        public event EventHandler<VirtualTimeState>? VirtualStateChanged;

        public void SetState(VirtualTimeState state, string? stableId)
        {
            VirtualState = state;
            CurrentSegment = stableId is null ? null : new(state, stableId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, null);
        }

        public void RaiseStateChanged(VirtualTimeState state)
            => VirtualStateChanged?.Invoke(this, state);

        public void RaiseMoment(BellMoment moment)
        {
            Current = moment;
            MomentReached?.Invoke(this, moment);
        }
    }
}
