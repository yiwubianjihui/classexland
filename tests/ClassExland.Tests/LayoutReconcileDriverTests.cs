using System.Reflection;
using ClassExland.Contracts;
using ClassExland.Features.Layout;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 布局对账的驱动选择（代码审查 P2-1）：宿主主计时器「事件对象拿到了、但委托没挂上」时，
/// 原实现让 AddEventHandler 的异常冒泡到 StartAsync 的 catch，而兜底分支只看
/// <c>_mainTimerEvent is null</c> → 事件字段已赋值，于是 1 秒兜底循环没启动、启动对账也没做，
/// 布局只在铃声/虚拟状态变化时切换，彻底失去每秒纠偏。
/// 现在判据换成「是否真正挂上」（_tickAttached），挂接失败在方法内吞掉并清干净状态。
/// </summary>
public class LayoutReconcileDriverTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "cx-tick-" + Guid.NewGuid().ToString("N"));

    public LayoutReconcileDriverTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录留给系统回收 */ }
    }

    private (LayoutModule module, CountingTimeline timeline, RecordingApplier applier) NewModule()
    {
        var paths = new PluginPaths(_root);
        var store = new LayoutConfigStore(paths);
        Assert.True(store.TrySave(new LayoutConfig { Enabled = true, ClassComponentConfig = "Math" }));
        var timeline = new CountingTimeline();
        var applier = new RecordingApplier();
        return (new LayoutModule(timeline, applier, store, new LayoutLog(paths)), timeline, applier);
    }

    private static object? ReadPrivate(object target, string name)
        => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target);

    private static void WritePrivate(object target, string name, object? value)
        => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(target, value);

    private static bool TryAttach(LayoutModule module, object service, EventInfo ev)
    {
        var method = typeof(LayoutModule).GetMethod("TryAttachMainTimer",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (bool)method!.Invoke(module, new object[] { service, ev, ev.EventHandlerType! })!;
    }

    [Fact]
    public void 挂接抛异常时清空事件字段并报告未挂上()
    {
        var (module, _, _) = NewModule();
        var service = new BrokenTimerService();
        var ev = typeof(BrokenTimerService).GetEvent(nameof(BrokenTimerService.PostMainTimerTicked))!;

        Assert.False(TryAttach(module, service, ev));

        // 这三个字段决定 StartAsync 走哪条驱动路径，必须回到「没挂上」。
        Assert.Null(ReadPrivate(module, "_mainTimerEvent"));
        Assert.Null(ReadPrivate(module, "_mainTimerDelegate"));
        Assert.Equal(false, ReadPrivate(module, "_tickAttached"));
        module.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    [Fact]
    public void 挂接成功时确实收到宿主tick()
    {
        var (module, timeline, _) = NewModule();
        var service = new WorkingTimerService();
        var ev = typeof(WorkingTimerService).GetEvent(nameof(WorkingTimerService.PostMainTimerTicked))!;

        Assert.True(TryAttach(module, service, ev));
        Assert.Equal(true, ReadPrivate(module, "_tickAttached"));

        var before = timeline.VirtualStateReads;
        service.RaiseTick();
        Assert.True(WaitUntil(() => timeline.VirtualStateReads > before, 2000),
            "挂接成功后 tick 必须真正驱动一次对账");
        module.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task 宿主tick不可用_StartAsync启动1秒兜底循环()
    {
        var (module, timeline, _) = NewModule();
        // 测试进程里没有宿主 ILessonsService，SubscribeHostTimer 走到「拿不到服务」，
        // 等价于现场「事件对象存在但没挂上」的失败路径。
        await module.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal(false, ReadPrivate(module, "_tickAttached"));
            var once = timeline.VirtualStateReads;
            Assert.True(once >= 1, "启动时必须先对账一次");
            // 1 秒循环在跑 → 时间轴会在随后每秒被读一次；只对账一次的话这个数不会涨。
            Assert.True(WaitUntil(() => timeline.VirtualStateReads >= once + 1, 4000),
                "宿主 tick 不可用时必须启动 1 秒兜底对账循环");
        }
        finally
        {
            await module.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task 宿主tick已挂上_StartAsync不再叠加兜底循环()
    {
        var (module, timeline, _) = NewModule();
        // 模拟订阅成功：StartAsync 的分支必须只看「真正挂上了」，而不是事件对象是否存在。
        WritePrivate(module, "_tickAttached", true);
        await module.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(timeline.VirtualStateReads >= 1, "启动时应立即对账一次");
            var atStart = timeline.VirtualStateReads;
            await Task.Delay(2500);
            Assert.Equal(atStart, timeline.VirtualStateReads);   // 没有第二条每秒循环
        }
        finally
        {
            WritePrivate(module, "_tickAttached", false);       // 假挂接，别真去反注册
            await module.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void 订阅过程自身不向外抛异常()
    {
        var (module, _, _) = NewModule();
        var ex = Record.Exception(() => module.StartAsync(CancellationToken.None).GetAwaiter().GetResult());
        Assert.Null(ex);
        module.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task 事件对象存在但没挂上_仍然必须启动兜底循环()
    {
        var (module, timeline, _) = NewModule();
        // 精确复现 P2-1 的形状：事件字段已被赋值（旧代码据此认为「已订阅」），但挂接没成功。
        WritePrivate(module, "_mainTimerEvent",
            typeof(WorkingTimerService).GetEvent(nameof(WorkingTimerService.PostMainTimerTicked)));
        WritePrivate(module, "_mainTimerDelegate", new EventHandler((_, _) => { }));
        WritePrivate(module, "_tickAttached", false);

        await module.StartAsync(CancellationToken.None);
        try
        {
            var once = timeline.VirtualStateReads;
            Assert.True(once >= 1, "启动时必须先对账一次");
            Assert.True(WaitUntil(() => timeline.VirtualStateReads >= once + 1, 4000),
                "只看事件对象存在会让兜底循环与启动对账一起消失（旧行为），必须按是否真正挂上分支");
        }
        finally
        {
            await module.StopAsync(CancellationToken.None);
        }
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(100);
        }
        return condition();
    }

    /// <summary>宿主事件 add 访问器直接抛异常——审查里那条「对象存在但委托没挂上」的路径。</summary>
    private sealed class BrokenTimerService
    {
        public event EventHandler PostMainTimerTicked
        {
            add => throw new InvalidOperationException("模拟宿主事件不可挂接");
            remove { /* 宿主移除时不应抛 */ }
        }
    }

    private sealed class WorkingTimerService
    {
        private event EventHandler? Ticked;

        public event EventHandler PostMainTimerTicked
        {
            add => Ticked += value;
            remove => Ticked -= value;
        }

        public void RaiseTick() => Ticked?.Invoke(this, EventArgs.Empty);
    }

    private sealed class RecordingApplier : ILayoutApplier
    {
        public LayoutSnapshot? ReadCurrent() => null;

        public Task<LayoutApplyResult> ApplyAsync(LayoutApplyRequest request, CancellationToken ct = default)
            => Task.FromResult(new LayoutApplyResult(true, "ok"));

        public Task<LayoutApplyResult> ApplyAsync(LayoutTargetKind target, LayoutConfig config,
            CancellationToken ct = default) => Task.FromResult(new LayoutApplyResult(true, "ok"));

        public IReadOnlyList<string> GetComponentConfigNames() => Array.Empty<string>();
    }

    /// <summary>统计 ReconcileAsync 每轮必然读取的时间轴属性，用它判断「每秒驱动」是否真的在跑。</summary>
    private sealed class CountingTimeline : IBellTimeline
    {
        public int VirtualStateReads;

        public VirtualTimeState VirtualState
        {
            get
            {
                Interlocked.Increment(ref VirtualStateReads);
                return VirtualTimeState.None;
            }
        }

        public BellMoment? Current => null;
        public DateTimeOffset? NextBellAt => null;
        public BellMoment? NextPrepareBell => null;
        public IReadOnlyList<TimelineSegment> Segments => Array.Empty<TimelineSegment>();
        public TimelineSegment? CurrentSegment => null;
        public event EventHandler<BellMoment>? MomentReached { add { } remove { } }
        public event EventHandler<VirtualTimeState>? VirtualStateChanged { add { } remove { } }
    }
}
