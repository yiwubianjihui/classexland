using System.Runtime.CompilerServices;
using ClassExland.Contracts;
using ClassExland.Features.Layout;
using ClassExland.Features.Lucky;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 每秒读取的配置存储必须缓存（Task D2）：布局对账与幸运摇人广播都挂在宿主主计时器上，
/// 原来每一拍都读盘+反序列化，教室机上表现为周期性卡顿。
/// </summary>
public class ConfigStoreCacheTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "cx-store-cache-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 临时目录留给系统回收 */ }
    }

    private PluginPaths Paths => new(_root);

    private string LayoutPath => Paths.Get(ConfigFiles.Layout);
    private string LuckyPath => Paths.Get(ConfigFiles.Lucky);

    [Fact]
    public void 布局配置_文件被外部改写后立即读到新值()
    {
        // 这两个存储没有开 PropertyNameCaseInsensitive，落盘就是 PascalCase，测试必须按真实字段名写。
        var store = new LayoutConfigStore(Paths);
        File.WriteAllText(LayoutPath, "{\"Enabled\":false,\"ClassComponentConfig\":\"Default\"}");
        Assert.False(store.Load().Enabled);
        Assert.False(store.Load().Enabled);   // 第二次走缓存，结果必须一致

        File.WriteAllText(LayoutPath,
            "{\"Enabled\":true,\"ClassComponentConfig\":\"Default\",\"BreakComponentConfig\":\"offclass\"}");
        Assert.True(store.Load().Enabled);
    }

    [Fact]
    public void 布局配置_调用方改副本不会污染缓存()
    {
        var store = new LayoutConfigStore(Paths);
        File.WriteAllText(LayoutPath, "{\"Enabled\":false,\"ClassComponentConfig\":\"Default\"}");
        Assert.False(store.Load().Enabled);

        // 设置页会先改再校验；校验失败的编辑绝不能通过缓存直接影响对账。
        store.Load().Enabled = true;
        Assert.False(store.Load().Enabled);
    }

    [Fact]
    public void 布局配置_保存后立即可读到新值()
    {
        var store = new LayoutConfigStore(Paths);
        File.WriteAllText(LayoutPath, "{\"Enabled\":false,\"ClassComponentConfig\":\"Default\"}");
        Assert.False(store.Load().Enabled);

        Assert.True(store.TrySave(new LayoutConfig { Enabled = true, ClassComponentConfig = "Default" }));
        Assert.True(store.Load().Enabled);
    }

    [Fact]
    public void 幸运摇人配置_保存与外部改写都能立即生效且副本隔离()
    {
        var store = new LuckyConfigStore(Paths);
        Assert.False(store.Load().Enabled);       // 默认关闭，首次读会落一份默认配置

        store.Load().Enabled = true;              // 改的是副本
        Assert.False(store.Load().Enabled);

        Assert.True(store.Save(new LuckyConfig { Enabled = true, PollIntervalSeconds = 7 }));
        var reloaded = store.Load();
        Assert.True(reloaded.Enabled);
        Assert.Equal(7, reloaded.PollIntervalSeconds);

        File.WriteAllText(LuckyPath, "{\"Enabled\":false,\"PollIntervalSeconds\":3,\"HistoryPath\":\"x\"}");
        Assert.False(store.Load().Enabled);
        Assert.Equal(3, store.Load().PollIntervalSeconds);
    }

    [Fact]
    public void 幸运摇人_损坏配置退回默认且不留下坏缓存()
    {
        var store = new LuckyConfigStore(Paths);
        store.Load();
        File.WriteAllText(LuckyPath, "{ this is not json");
        Assert.False(store.Load().Enabled);

        File.WriteAllText(LuckyPath, "{\"Enabled\":true,\"PollIntervalSeconds\":4}");
        Assert.True(store.Load().Enabled);
    }

    [Fact]
    public void 布局对账_宿主tick可用时不再叠加一秒兜底循环()
    {
        var module = SourceOf("src/ClassExland/Features/Layout/LayoutModule.cs");
        // 判据是「确实挂上了」而不是「事件对象存在」：事件对象拿到后 AddEventHandler 仍可能抛
        // （审查 P2-1），只看事件对象会让兜底循环和启动对账一起消失。
        var guard = module.IndexOf("if (!_tickAttached)", StringComparison.Ordinal);
        Assert.True(guard > 0, "找不到按主计时器实际挂接结果分支的守卫");
        Assert.DoesNotContain("if (_mainTimerEvent is null)", module, StringComparison.Ordinal);
        Assert.Contains("主计时器已挂接={_tickAttached}", module, StringComparison.Ordinal);

        var loopAt = module.IndexOf("_ = ReconcileUntilStoppedAsync(_stopCts.Token);", StringComparison.Ordinal);
        Assert.True(loopAt > guard, "1 秒兜底循环必须在订阅失败分支里启动");
        Assert.True(loopAt - guard < 400, "兜底循环启动与守卫距离过远，可能不在同一分支");
        Assert.Equal(1, Count(module, "_ = ReconcileUntilStoppedAsync(_stopCts.Token);"));
        Assert.Contains("_ = ReconcileOnceAsync(_stopCts.Token);", module, StringComparison.Ordinal);

        // 挂接过程自己吞异常并清状态，StartAsync 才能走到兜底分支。
        var attach = module.IndexOf("private bool TryAttachMainTimer", StringComparison.Ordinal);
        Assert.True(attach > 0, "找不到 TryAttachMainTimer");
        var attachBody = module.Substring(attach, module.IndexOf("private void OnMainTimerTicked", attach,
            StringComparison.Ordinal) - attach);
        Assert.Contains("catch (Exception ex)", attachBody, StringComparison.Ordinal);
        Assert.Contains("_tickAttached = false;", attachBody, StringComparison.Ordinal);
        Assert.Contains("_mainTimerEvent = null;", attachBody, StringComparison.Ordinal);
        Assert.Contains("_tickAttached = true;", attachBody, StringComparison.Ordinal);
        Assert.Contains("TryAttachMainTimer(lessons, mainTimerEvent, handlerType)", module, StringComparison.Ordinal);
    }

    [Fact]
    public void 幸运摇人关闭时不每秒读盘且轮询走节流入口()
    {
        var code = SourceOf("src/ClassExland/Features/Lucky/LuckyBroadcastService.cs");
        var poll = code.Substring(code.IndexOf("private void Poll()", StringComparison.Ordinal), 400);
        Assert.Contains("LoadCfgForTick();", poll, StringComparison.Ordinal);
        Assert.DoesNotContain("_store.Load();", poll, StringComparison.Ordinal);
        Assert.Contains("DisabledRecheckSeconds", code, StringComparison.Ordinal);
    }

    [Fact]
    public void 预备铃服务不再用开始时刻后缀判断最后一节课()
    {
        var service = SourceOf("src/ClassExland/Features/Bell/BellTimelineService.cs");
        Assert.DoesNotContain("EndsWith(suffix", service, StringComparison.Ordinal);
        Assert.Contains("BellTimelineCalculator.LastClassSlotId(slots)", service, StringComparison.Ordinal);
        Assert.Contains("CommitSchedule(now, signature);", service, StringComparison.Ordinal);
        // 签名必须等 Build 成功后才提交，否则异常会被「签名没变」挡死、无法自愈。
        Assert.True(service.IndexOf("CommitSchedule(now, signature);", StringComparison.Ordinal) > 0);
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(needle, at + 1, StringComparison.Ordinal)) count++;
        return count;
    }

    private static string SourceOf(string relativePath)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), relativePath));

    private static string FindRepoRoot([CallerFilePath] string sourcePath = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(sourcePath)!);
        for (var i = 0; i < 6 && directory is not null; i++)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ClassExland.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("找不到仓库根目录。");
    }
}
