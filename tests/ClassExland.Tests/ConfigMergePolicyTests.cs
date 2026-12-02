using ClassExland.Features.Remote;
using Xunit;

namespace ClassExland.Tests;

/// <summary>
/// 逐文件三方合并的回归测试。对应 2026-12-02 的覆盖事故：
/// 旧实现只有「本地脏/干净」布尔值，云端一变就整份覆盖；这里锁定
/// 「只有相对共同祖先真的变了才写入、冲突绝不静默选一边」。
/// </summary>
public class ConfigMergePolicyTests
{
    private const string Base = """
    {
      "ClassScale": 0.75,
      "Targets": {
        "晚间食": { "ComponentConfig": "dinnerbreak", "Scale": 0.7 }
      },
      "TimeRules": [
        { "Name": "晚间食", "StartTime": "17:05:00" }
      ]
    }
    """;

    [Fact]
    public void 本地与远端一致_不动作()
    {
        var r = ConfigMergePolicy.Decide(Base, Base, Base);
        Assert.Equal(ConfigMergeDecision.Noop, r.Decision);
    }

    [Fact]
    public void 本地未变远端更新_应用远端()
    {
        var remote = Base.Replace("0.75", "0.8");
        var r = ConfigMergePolicy.Decide(Base, Base, remote);
        Assert.Equal(ConfigMergeDecision.ApplyRemote, r.Decision);
        Assert.Equal(remote, r.MergedText);
    }

    [Fact]
    public void 远端未变本地更新_保留本地()
    {
        var local = Base.Replace("0.75", "0.7");
        var r = ConfigMergePolicy.Decide(Base, local, Base);
        Assert.Equal(ConfigMergeDecision.KeepLocal, r.Decision);
    }

    [Fact]
    public void 没有base但本地哈希未变_采用远端()
    {
        var remote = Base.Replace("0.75", "0.8");
        var r = ConfigMergePolicy.Decide(null, Base, remote, localKnownUnchanged: true);
        Assert.Equal(ConfigMergeDecision.ApplyRemote, r.Decision);
    }

    [Fact]
    public void 没有base且两边都不同_冲突且保留本地()
    {
        var local = Base.Replace("0.75", "0.7");
        var remote = Base.Replace("0.75", "0.8");
        var r = ConfigMergePolicy.Decide(null, local, remote);
        Assert.Equal(ConfigMergeDecision.Conflict, r.Decision);
        Assert.Equal(local, r.MergedText);
    }

    [Fact]
    public void JSON合并_不相交的键两边都保留()
    {
        var local = Base.Replace("0.75", "0.7");           // ClassScale 本地改
        var remote = Base.Replace("17:05:00", "17:10:00"); // TimeRules 远端改
        var r = ConfigMergePolicy.Decide(Base, local, remote);

        Assert.Equal(ConfigMergeDecision.Merged, r.Decision);
        Assert.Empty(r.ConflictPaths);
        Assert.Contains("\"ClassScale\": 0.7", r.MergedText);
        Assert.Contains("17:10:00", r.MergedText);
    }

    [Fact]
    public void JSON合并_嵌套对象的不相交键也合并()
    {
        var local = Base.Replace("\"Scale\": 0.7", "\"Scale\": 0.6");
        var remote = Base.Replace("\"ComponentConfig\": \"dinnerbreak\"", "\"ComponentConfig\": \"Default\"");
        var r = ConfigMergePolicy.Decide(Base, local, remote);

        Assert.Equal(ConfigMergeDecision.Merged, r.Decision);
        Assert.Contains("\"ComponentConfig\": \"Default\"", r.MergedText);
        Assert.Contains("\"Scale\": 0.6", r.MergedText);
    }

    [Fact]
    public void JSON合并_同一键改成不同值_冲突且保留本地()
    {
        var local = Base.Replace("0.75", "0.7");
        var remote = Base.Replace("0.75", "0.8");
        var r = ConfigMergePolicy.Decide(Base, local, remote);

        Assert.Equal(ConfigMergeDecision.Conflict, r.Decision);
        Assert.Contains("$.ClassScale", r.ConflictPaths);
        Assert.Contains("\"ClassScale\": 0.7", r.MergedText);
    }

    [Fact]
    public void JSON合并_同一键改成相同值_不算冲突()
    {
        var local = Base.Replace("0.75", "0.8");
        var remote = Base.Replace("0.75", "0.8");
        var r = ConfigMergePolicy.Decide(Base, local, remote);
        Assert.Equal(ConfigMergeDecision.Noop, r.Decision);
    }

    [Fact]
    public void JSON合并_数组整体原子_单边修改取单边()
    {
        var local = Base.Replace("\"StartTime\": \"17:05:00\"", "\"StartTime\": \"17:10:00\"");
        var remote = Base.Replace("0.75", "0.8");
        var r = ConfigMergePolicy.Decide(Base, local, remote);

        Assert.Equal(ConfigMergeDecision.Merged, r.Decision);
        Assert.Contains("17:10:00", r.MergedText);
        Assert.Contains("0.8", r.MergedText);
    }

    [Fact]
    public void JSON合并_数组两边都改_冲突()
    {
        var local = Base.Replace("\"StartTime\": \"17:05:00\"", "\"StartTime\": \"17:10:00\"");
        var remote = Base.Replace("\"StartTime\": \"17:05:00\"", "\"StartTime\": \"17:15:00\"");
        var r = ConfigMergePolicy.Decide(Base, local, remote);

        Assert.Equal(ConfigMergeDecision.Conflict, r.Decision);
        Assert.Contains("$.TimeRules", r.ConflictPaths);
        Assert.Contains("17:10:00", r.MergedText);
    }

    [Fact]
    public void 本地删除远端未改_保留删除()
    {
        var r = ConfigMergePolicy.Decide(Base, null, Base);
        Assert.Equal(ConfigMergeDecision.KeepLocal, r.Decision);
    }

    [Fact]
    public void 本地删除远端修改_冲突()
    {
        var remote = Base.Replace("0.75", "0.8");
        var r = ConfigMergePolicy.Decide(Base, null, remote);
        Assert.Equal(ConfigMergeDecision.Conflict, r.Decision);
    }

    [Fact]
    public void 远端删除本地未改_删除本地()
    {
        var r = ConfigMergePolicy.Decide(Base, Base, null);
        Assert.Equal(ConfigMergeDecision.DeleteLocal, r.Decision);
    }

    [Fact]
    public void 非法JSON两边都改_冲突且保留本地()
    {
        var local = "{ \"a\": 1 ";
        var remote = "{ \"a\": 2 }";
        var r = ConfigMergePolicy.Decide("{}", local, remote);
        Assert.Equal(ConfigMergeDecision.Conflict, r.Decision);
        Assert.Equal(local, r.MergedText);
    }

    [Fact]
    public void 合并结果保留中文不转义()
    {
        var local = Base.Replace("0.75", "0.7");
        var remote = Base.Replace("17:05:00", "17:10:00");
        var r = ConfigMergePolicy.Decide(Base, local, remote);
        Assert.Contains("晚间食", r.MergedText);
        Assert.DoesNotContain("\\u665A", r.MergedText);
    }

    [Fact]
    public void 没有base但远端哈希未变_保留本地()
    {
        var local = Base.Replace("0.75", "0.7");
        var r = ConfigMergePolicy.Decide(null, local, Base,
            localKnownUnchanged: false, remoteKnownUnchanged: true);
        Assert.Equal(ConfigMergeDecision.KeepLocal, r.Decision);
    }
}
