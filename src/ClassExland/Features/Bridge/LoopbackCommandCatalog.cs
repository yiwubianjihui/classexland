namespace ClassExland.Features.Bridge;

/// <summary>Loopback 看板允许执行的命令及参数元数据。CLI/管道的完整命令集不受此白名单限制。</summary>
public static class LoopbackCommandCatalog
{
    public sealed record CommandArgumentDefinition(
        string Name,
        string Label,
        string Type = "text",
        bool Required = false,
        string? DefaultValue = null,
        string? Hint = null);

    public sealed record CommandDefinition(
        string Name,
        string Label,
        string Category,
        string Description,
        string DefaultArgsJson,
        IReadOnlyList<CommandArgumentDefinition> Arguments)
    {
        public bool IsWrite => CommandNames.IsWrite(Name);
        public bool Dangerous => CommandNames.IsDangerous(Name);
    }

    /// <summary>
    /// 不开放任意路径导入/导出、备份原样恢复、迁移和 shell：
    /// 这些能力要么会绕过安全配置范围，要么不是可审计的结构化配置操作。
    /// </summary>
    public static readonly IReadOnlyList<CommandDefinition> Definitions = new[]
    {
        Def(CommandNames.Status, "运行状态", "状态", "读取当前上课状态、下一节课与 IPC 状态。", "{}"),
        Def(CommandNames.Version, "插件版本", "状态", "读取插件版本与桥协议版本。", "{}"),
        Def(CommandNames.Plugin.Status, "插件更新状态", "更新", "读取当前/远端插件版本、更新阶段、上次错误与待重启状态。", "{}"),
        Def(CommandNames.Plugin.Check, "检查插件更新", "更新", "只读检查远端插件版本，不下载、不应用更新。", "{}"),
        Def(CommandNames.Plugin.Update, "下载或应用插件更新", "更新", "下载、校验并暂存更新；默认只暂存不重启，restart=now 才应用并重启。高危操作。", """{"restart":"auto","confirm":""}""",
            Arg("restart", "重启方式", hint: "auto：仅下载暂存，不重启；now：应用并请求重启"),
            Arg("confirm", "二次确认", hint: "Apply 时必须填 yes")),
        Def(CommandNames.Web.Commands, "命令清单", "状态", "读取本白名单及参数元数据。", "{}"),
        Def(CommandNames.Remote.Status, "远程同步状态", "远程", "读取远程开关、版本、同步结果与最近上传时间。", "{}"),
        Def(CommandNames.Remote.Sync, "立即同步", "远程", "拉取并应用服务端配置；本地有未上传改动时不会覆盖。", "{}"),
        Def(CommandNames.Remote.Poll, "检查远程版本", "远程", "只检查服务端版本，不应用配置。", "{}"),
        Def(CommandNames.Remote.Upload, "上传本机配置", "远程", "上传本机配置；服务端发生分叉时进入待审队列。", "{}"),
        Def(CommandNames.Remote.Enable, "启用远程同步", "远程", "启用远程同步与轮询。", "{}"),
        Def(CommandNames.Remote.Disable, "停用远程同步", "远程", "停用远程同步，不影响本机使用。", "{}"),
        Def(CommandNames.Remote.Server, "设置远程服务器", "远程", "设置或清除远程站地址。", """{"set":"https://example.com","clear":false}""",
            Arg("set", "服务器地址", hint: "http/https URL；清空时使用 clear=true"),
            Arg("clear", "清除地址", "boolean")),
        Def(CommandNames.Remote.Versions, "远程版本历史", "版本", "读取 Remote 服务提供的版本历史；旧服务会明确返回不可用。", "{}"),
        Def(CommandNames.Remote.VersionDiff, "远程版本 Diff", "版本", "比较两个远程历史提交；to 留空时与当前历史 head 比较。", """{"from":"","to":""}""",
            Arg("from", "起始版本 ID", required: true),
            Arg("to", "目标版本 ID", hint: "留空表示当前历史 head")),
        Def(CommandNames.Remote.Rollback, "回滚远程版本", "版本", "要求 Remote 服务发布指定历史版本；成功后仍需同步到本机。", """{"version":"","confirm":""}""",
            Arg("version", "远程版本 ID", required: true), Arg("confirm", "二次确认", hint: "Apply 时必须填 yes")),
        Def(CommandNames.Config.Versions, "配置版本", "版本", "读取远程当前版本、本机配置指纹与安全备份快照。", "{}"),
        Def(CommandNames.Config.VersionDiff, "本机版本 Diff", "版本", "比较安全备份快照与当前配置；绝不返回 bridge/remote 密钥。", """{"version":""}""",
            Arg("version", "本机快照 ID", required: true, hint: "full-*.zip 或 changes/时间戳")),
        Def(CommandNames.Config.Rollback, "回滚本机安全配置", "版本", "从本机快照恢复 bell/duty/activity/layout/core-snapshot；不恢复密钥文件。", """{"version":"","confirm":""}""",
            Arg("version", "本机快照 ID", required: true), Arg("confirm", "二次确认", hint: "Apply 时必须填 yes")),
        Def(CommandNames.Backup.List, "备份列表", "版本", "读取插件备份目录索引。", "{}"),
        Def(CommandNames.Config.Snapshot, "创建安全备份", "版本", "创建包含可回滚配置的完整安全快照，不包含密钥文件。", "{}"),

        Def(CommandNames.Bell.List, "预备铃列表", "铃声", "读取全部上课段与当前预备铃设置。", "{}"),
        Def(CommandNames.Bell.Set, "调整预备铃", "铃声", "按课程序号或 slot id 调整提前量。", """{"index":1,"prep":120}""",
            Arg("index", "课程序号", "number", hint: "优先使用 bell.list 返回的 index"),
            Arg("slot", "Slot ID", hint: "与 index 二选一"),
            Arg("prep", "提前秒数", "number", required: true, hint: "0–600")),
        Def(CommandNames.Bell.Preview, "预览预备铃调整", "铃声", "只预览 bell.set，不写入。", """{"index":1,"prep":120}""",
            Arg("index", "课程序号", "number"), Arg("slot", "Slot ID"), Arg("prep", "提前秒数", "number", required: true)),

        Def(CommandNames.Duty.Show, "值日表", "值日", "读取当天或指定日期的值日安排。", """{"date":""}""",
            Arg("date", "日期", hint: "yyyy-MM-dd；留空为今天")),
        Def(CommandNames.Duty.Edit, "编辑值日配置", "值日", "修改 duty.json 的指定 JSON 路径。", """{"path":"activePlanIndex","value":0}""",
            Arg("path", "点分 JSON 路径", required: true), Arg("value", "新值 JSON", required: true)),
        Def(CommandNames.Duty.Rotate, "切换值日批次", "值日", "切换根级 activePlanIndex。", """{"to":0}""",
            Arg("to", "批次序号", "number", required: true, hint: "从 0 开始")),
        Def(CommandNames.Duty.Complete, "记录值日完成", "值日", "写入指定日期、项目的完成记录。", """{"date":"","item":""}""",
            Arg("date", "日期", hint: "yyyy-MM-dd；留空为今天"), Arg("item", "项目", required: true)),

        Def(CommandNames.Activity.List, "活动列表", "活动", "读取活动提醒配置。", "{}"),
        Def(CommandNames.Activity.Add, "添加活动", "活动", "添加一个活动提醒节点。", """{"name":"新的活动","periods":"12:00,17:30"}""",
            Arg("name", "活动名称", required: true), Arg("periods", "提醒时间", hint: "HH:mm，逗号分隔"),
            Arg("mode", "轮换模式", hint: "Month/Week 等模块支持的值")),
        Def(CommandNames.Activity.Edit, "编辑活动节点", "活动", "按活动 id 修改 JSON 路径。", """{"id":"","path":"name","value":"新的名称"}""",
            Arg("id", "活动 ID", required: true), Arg("path", "JSON 路径", required: true), Arg("value", "新值 JSON", required: true)),
        Def(CommandNames.Activity.Test, "测试活动提醒", "活动", "立即触发一次活动提醒。", """{"id":"all"}""",
            Arg("id", "活动 ID", hint: "all 表示全部")),

        Def(CommandNames.Layout.Current, "当前布局", "布局", "读取当前布局与虚拟状态。", "{}"),
        Def(CommandNames.Layout.Switch, "切换布局", "布局", "切换到已配置的布局目标。", """{"to":"class"}""",
            Arg("to", "布局目标", required: true, hint: "class/break 或已配置名称")),
        Def(CommandNames.Config.Get, "读取配置", "配置", "读取配置摘要或指定安全配置文件。", """{"file":"bell.json"}""",
            Arg("file", "文件名", hint: "bell.json/duty.json/activities.json/layout.json/classisland-snapshot.json")),
        Def(CommandNames.Config.Set, "修改配置节点", "配置", "修改指定 JSON 路径；这是高危操作。", """{"file":"bell.json","path":"defaultPrepSeconds","value":120}""",
            Arg("file", "文件名", required: true), Arg("path", "点分 JSON 路径", required: true), Arg("value", "新值 JSON", required: true)),
        Def(CommandNames.Config.Diff, "配置差异摘要", "配置", "比较当前配置与最近备份。", "{}"),
        Def(CommandNames.Config.Doctor, "配置健康检查", "配置", "检查 JSON、关键字段与桥端点。", "{}"),

        Def(CommandNames.Profile.List, "班级档案列表", "档案", "读取可切换的宿主档案。", "{}"),
        Def(CommandNames.Profile.Current, "当前班级档案", "档案", "读取当前档案路径。", "{}"),
        Def(CommandNames.Profile.Switch, "切换班级档案", "档案", "切换当前班级，影响课表、值日等配置。", """{"to":"","confirm":""}""",
            Arg("to", "档案路径", required: true), Arg("confirm", "二次确认", hint: "Apply 时必须填 yes")),
        Def(CommandNames.ClassState.Set, "强制虚拟状态", "状态", "临时强制上课/课间/放学等状态。", """{"to":"OnClass","confirm":""}""",
            Arg("to", "虚拟状态", required: true, hint: "None/PrepareOnClass/OnClass/Breaking/AfterSchool"),
            Arg("confirm", "二次确认", hint: "Apply 时必须填 yes")),
        Def(CommandNames.Lucky.Status, "Lucky 联动状态", "其他", "读取 LuckyPicker 联动状态。", "{}"),
        Def(CommandNames.Lucky.Announce, "临时广播", "其他", "广播一段临时文字，不修改配置。", """{"text":""}""",
            Arg("text", "广播内容", required: true)),
        Def(CommandNames.Lucky.Push, "推送抽签结果", "其他", "按 id 幂等推送 LuckyPicker 抽签文字。", """{"id":"","text":""}""",
            Arg("id", "幂等 ID", required: true), Arg("text", "抽签文字", required: true)),
        Def(CommandNames.Audit.List, "最近命令审计", "其他", "读取最近命令审计记录。", """{"take":50}""",
            Arg("take", "条数", "number", hint: "1–200")),
        Def(CommandNames.Web.Stop, "停止管理页", "其他", "停止 Loopback 管理页；需要重新从 CLI 启动。", """{"confirm":""}""",
            Arg("confirm", "二次确认", hint: "Apply 时必须填 yes"))
    };

    private static readonly HashSet<string> Allowed = new(
        Definitions.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);

    public static bool IsAllowed(string? command)
        => !string.IsNullOrWhiteSpace(command) && Allowed.Contains(command.Trim());

    public static CommandDefinition? Find(string? command)
        => Definitions.FirstOrDefault(x => string.Equals(x.Name, command?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static CommandDefinition Def(
        string name, string label, string category, string description, string defaultArgsJson,
        params CommandArgumentDefinition[] arguments)
        => new(name, label, category, description, defaultArgsJson, arguments);

    private static CommandArgumentDefinition Arg(
        string name, string label, string type = "text", bool required = false,
        string? defaultValue = null, string? hint = null)
        => new(name, label, type, required, defaultValue, hint);
}
