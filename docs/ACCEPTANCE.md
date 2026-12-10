# 验收清单（ClassExland 1.0.0.44）

> **修订说明（2026-12-11）**：本文件原为 v1.0.0.0 / 1.0.0.1 时代的清单，多处与 1.0.0.41–44 的实际行为不符。
> 最典型的一条：原「值日组件空数据显示『暂无安排』」在 1.0.0.44 已改为**无人时整块隐藏且整行一起收起**，
> 组件层不再有「暂无安排」占位。本次按代码重写，**每条都给出实现位置与验证方式**，不采信旧文档表述。
> 历史验收记录整体移入文末附录并标注过期（保留作过程证据，不再作为当前判定依据）。
>
> 判定口径：
> - `[x]` = 本次或既往有**可复现证据**（单测 / 静态核对 / 配置校验脚本 / 实机日志），证据列写明来源；
> - `[ ]` = 行为已由代码确定，但**仍需教室实机确认**（涉及宿主渲染、Harmony、真实网络）。

## 0. 基线

| 项 | 值 |
|---|---|
| 代码基线 | `main` = `5af8c07`（`feat/remote-plugin-update-20261201` @ `31efdae` 的合并结果），`origin/main` 同步 |
| 插件版本 | `src/ClassExland/manifest.yml:6` = `1.0.0.44`；`src/ClassExland/ClassExland.csproj:10` = `1.0.0.44` |
| 宿主 | ClassIsland 2.1.0.1（插件 API `2.0.0.0`） |
| 构建工具链 | .NET SDK 8.0.427 |
| 两班配置权威副本 | `D:\我的文档\教学喵喵包\ClassIsland-19\|20\data`（不在 git） |

本次实测命令与结果（2026-12-11，在全新检出的合并结果上运行，无历史 `bin/obj`）：

```
dotnet build src/ClassExland/ClassExland.csproj -c Release  → 已成功生成，19 个警告 / 0 个错误
dotnet test ClassExland.sln -c Release                      → 失败 0，通过 549，跳过 0，总计 549
python tools/verify_classroom_config.py --root "D:/我的文档/教学喵喵包"  → "ok": true（19、20 两班）
```

## A. 静态与构建（可自动化，全部本次复跑通过）

- [x] **8 个功能模块注册齐全**：`AddClassFlow` / `AddBell` / `AddDuty` / `AddLayout` / `AddRemoteSync` / `AddPluginUpdate` / `AddLucky` / `AddCommandBridge` —— `src/ClassExland/Plugin.cs:43-50`。
      *（原清单写「5 个注册扩展」已过时：ClassFlow、PluginUpdate、Lucky 为后续新增。）*
- [x] **版本三处一致**：`manifest.yml:6`、`ClassExland.csproj:10` 均为 `1.0.0.44`；CI 另有版本一致性校验步骤。
- [x] **源码无硬编码凭据与服务器地址**：本次全量 grep `src/` —— 域名/IP（`yibianhui.cn`、`154.201.`）0 命中，
      `token|secret|password|hmac = "<字面量>"` 0 命中，`ghp_`/`AKIA` 0 命中。服务器地址与令牌只来自 `remote.json`。
- [x] **单测规模与结果**：57 个测试文件、549 项通过（`tests/ClassExland.Tests/`），覆盖 Bell / Duty / Layout /
      Remote / PluginUpdate / Lucky / ClassFlow / ConfigMerge / CLI 策略层。
- [x] **构建产物**：`Release` 构建尾部目标自动生成 `cipx/ClassExland.cipx` 并打印包内 MD5
      （本次 `0164978727B48CA6016C7D095EDA1409`）。
- [x] **构建警告可解释**：19 条警告为 CS0618（宿主过时对话框 API）、CS8604（可空实参）、CS1998（缺 await）、
      Avalonia AVLN3001（XAML 无公共构造函数）；均为既有告警，不影响功能，**未新增**。

## B. 值日表（本清单的核心修订）

- [x] **单行渲染 + 超长省略**：`[时段] 项目：姓名 · 项目：姓名`，超过 `MaxItems` 追加 `…` ——
      `Features/Duty/Controls/DutyComponent.cs:96-103`。
- [x] **「无人」判定包含"时段存在但人员全为空白"**：`DutyComponent.cs:105-108`
      （`hasPeople` 逐条检查 `!string.IsNullOrWhiteSpace(person.Name)`；`isEmpty = !hasPeople || 文本为空`）。
- [x] **无人时整块隐藏（不再显示「暂无安排」）**：`DutyComponent.cs:110-118`（标题/徽标/正文/分隔点按 `isEmpty` 收起）
      + `DutyFeaturePolicy.ShouldRenderComponent`（`Features/Duty/Models/DutySettings.cs:247-248`）
      + `RootCard.IsVisible`（`DutyComponent.cs:120-127`）。
      单测：`tests/ClassExland.Tests/DutyVisibilityTests.cs:8-18`（无人隐藏 / 有人显示 / 编辑模式保留占位）。
- [x] **编辑模式保留占位以便拖拽布局**：`DutyFeaturePolicy.IsComponentVisible` 的 `isManagementMode` 早返回
      （`DutySettings.cs:240`）与 `ShouldRenderComponent` 的 `|| isManagementMode`。
- [x] **整行隐藏由宿主规则集承担**：插件注册规则 `yibianhui.duty.hasPerson`（显示名「值日有人」）——
      `Features/Duty/DutyRegistration.cs:24-26`；规则 id 常量与状态位 `Features/Duty/DutyRulesetState.cs:9-25`；
      组件刷新时状态变化才 `IRulesetService.NotifyStatusChanged()` —— `DutyComponent.cs:83-87, 109`。
- [x] **两班配置已挂上该规则**：`offclass.json` 值日所在行（`Lines[1]`）`HideOnRule=true`，
      `Groups[0].Rules` 含 `{Id: classisland.lessons.timeState, Settings.State: 1}` 与
      `{Id: yibianhui.duty.hasPerson, IsReversed: true}`（19、20 班实测一致）。
      机器校验：`tools/verify_classroom_config.py:306-315` 断言该规则存在且反向，本次两班 `ok=true`。
      > 行级规则的「与/或」组合语义（`Groups[].Mode`）与 `timeState=1` 的枚举含义由宿主决定，
      > 本次未核宿主程序集，**以宿主规则集求值 + 实机目视为准**（见 H 节）。
- [x] **值日总开关按班生效**：19 班 `duty.json.enabled=true`，20 班 `=false`（实测读取权威副本）。
      20 班因此组件整体不显示，与「无人隐藏」是两条独立路径。
- [x] **时段回退语义**：课间/放学后展示最近一个已开始的时段，首节课前展示第一个时段 ——
      `Features/Duty/Services/DutyService.cs:82-95`。
- [x] **弹窗时长来自配置，不是写死值**：`DutyPopupCoordinator.cs:85` 取 `OverlayDurationSeconds` 并 Clamp 3–300 秒；
      19、20 班当前均为 **15 秒** → **原清单「约 17 秒后自动消失」作废**。
- [x] **下课值日提醒开关分班**：`DutyFeaturePolicy.CanShowClassEndReminder`（`DutySettings.cs:252-253`）；
      19 班 `EnableClassEndReminder=true`、20 班 `false`，`ClassEndDelaySeconds` 两班同为 120。
- [x] **「暂无安排」仍保留在提醒文案里（与上面不矛盾）**：弹窗/通知正文在名单为空时用兜底文案 ——
      `Features/Duty/Reminders/DutyReminderProvider.cs:203, 250`、`DutyReminderText.cs:13`。
      即：**主界面组件层不占位，文本提醒层有兜底**。
- [ ] 编辑模式下组件可选中、拖拽后落盘（需实机）。

## C. 预备铃与铃声

- [x] **提前量单一策略源**：`Features/Bell/BellPrepPolicy.cs:13-77` —— `Off` / `Fixed`（`-1`=无预备铃）/
      `ByBreak`（默认 10 分钟→120 秒、15 分钟→180 秒，规则表 `BellBreakPrepRule.cs:18`）；
      午休（时长 ≥ `lunchBreakMinutes`，默认 60，或名称含关键词）、间操、显式时间窗、超出阈值 +5 分钟容差的长课间 → 无预备铃。
      默认关键词 `{午休, 间操}`（`BellPrepPolicy.cs:16`），可被 `bell-options.json` 覆盖；
      运行前已由 `python tools/verify_classroom_config.py` 对两班逐课节比对「期望提前量 = 实际提前量」，本次全绿。
- [x] **随机铃声默认关闭**：DTO 默认 `RandomBellSoundEnabled = false`（`Features/Bell/BellSettings.cs:701`），
      两班 `bell-options.json` 实测**没有**该键 → 运行时按默认关闭；开关与候选池在设置页
      （`BellSettingsPage.axaml.cs:68-69, 216-217`），候选池为空表示全部内置铃声。
- [x] **内置铃声 13 首**：`Features/Bell/BuiltInBellSounds.cs:11-24`（`我和我的祖国…书店女孩`）。
      *（旧交接文档写「12 首」是 1.0.0.39 的数量；`CHANGELOG.md:55` 记录 1.0.0.40 新增第 13 首「书店女孩」。）*
- [ ] 预备铃静音、19 班开启「晴天」提示音、10 分钟课间也播：需实机在铃点时刻确认。

## D. 界面自动切换与组件位置

- [x] **启动不再依赖一次性延时**：`LayoutModule.StartAsync`（`Features/Layout/LayoutModule.cs:204-226`）订阅后进入
      持续对账循环，每秒低频重试（`LayoutModule.cs:380-393`）。
      *（v1.0.0.1 记录的「延后 1.5 s 再应用初始状态」机制已被该循环取代。）*
- [x] **按历史时点推导当前状态**，避免启动重放整上午的提醒与铃声：`Features/Bell/BellTimelineService.cs:394, 401`。
- [x] **整课节倒计时全时段普适**：只认物理 `CurrentSegment`（虚拟状态可能停留在已结束课节），
      无正在进行的课节/课间时不占位，编辑模式保留占位 —— `Features/Layout/Controls/CountdownComponent.cs:68-90`。
- [x] **远程状态组件位置**：上课/下课布局第一行顶层右对齐（`HorizontalAlignment=2`）、固定宽度 80；
      由 `tools/verify_classroom_config.py:294-304` 断言，实测两班 `Default.json`/`offclass.json` 均命中。
- [ ] 上课小界面 / 下课完整界面切换、拖堂顺延：需实机（历史日志证据见附录 A）。

## E. 远程同步状态显示

> 仅记录**展示层**事实。状态抖动的根因判定属另一条调查线，本清单不下结论。

- [x] **状态枚举 8 值**：`SyncState { Disabled, Idle, Syncing, UpToDate, UpdateAvailable, Failed, Uploaded, Pending }`
      —— `Features/Remote/RemoteModels.cs:180-191`。
- [x] **文案映射（5 种显示，非 4 种）**：`Features/Remote/RemoteStatusText.cs:12-22` ——
      `Syncing`/`UpdateAvailable`→「同步中」、`Pending`→「待审」、`Failed`→「失败」、
      `Uploaded`/`UpToDate`→「已同步」、`Disabled`→「已停用」、其余→「已同步」。
      组件取值入口 `Features/Layout/Controls/RemoteStatusComponent.cs:111-113`（`_remote?.Status.SyncState ?? Idle`）。
      *（原清单只写四种，缺「已停用」。）*
- [x] **公开状态不含凭据与配置原文**：`RemoteModels.cs:193` 起 `RemotePublicStatus` 的注释与字段集合。
- [x] **上传节流跳过原因可枚举**：`Features/Remote/RemoteSyncDedup.cs:10-46`（`UploadedThrottled` / `AttemptThrottled`）。
- [ ] 断网重试、验签失败回滚、白名单拒写：需实机或专用演练。

## F. 插件自身远程更新

- [x] 注册入口 `Features/Update/PluginUpdateRegistration.cs:14`（`Plugin.cs:48` 调用）；
      端点与环境解析 `PluginUpdateEndpoints.cs` / `PluginUpdateEnvironment.cs`。
- [x] 落盘切换在插件外进程完成：`src/ClassExland.Updater/`（`StagedUpdate.cs`、`UpdateDirectorySwitcher.cs`、
      `UpdateState.cs`、`UpdateWindowPolicy.cs`），避免插件自身替换被占用文件。
- [x] 单测覆盖：`PluginUpdate{Protocol,Service,State,Command,Registration,Updater,Window}Tests.cs` 等 8 个测试文件；
      通道清单生成 `tools/generate_plugin_update_manifest.py` + `tools/test_generate_plugin_update_manifest.py`。
- [ ] 教室机在真实网络下的长时稳定性：未压测（见 `docs/HANDOVER-20261211.md` 第 10 节 P4）。

## G. 运维 CLI 与配置安全

- [x] 命令清单与语义见 `docs/CLI.md`；写命令默认 dry-run、需 `--yes` 落盘（历史实测见附录 A）。
- [x] 配置写入有守护：`SafeConfigFileWriterTests.cs`、`HostConfigWriteGuardTests.cs`、`ConfigSnapshotGuardTests.cs`。

## H. 仍需教室实机确认（本轮不能替代）

1. 值日「无人整行收起」在两班的实际观感（尤其 `Groups[].Mode` 组合语义与宿主规则求值时机）。
2. 编辑模式选中/拖拽组件、布局切换后配置落盘。
3. 预备铃静音 + 19 班「晴天」提示音在铃点是否按预期播放（含 10 分钟课间）。
4. 下课延迟 120 秒弹窗、15 秒自动关闭、不重复排队。
5. 远程状态文字在上下课切换时的稳定性（另线调查中）。
6. 插件远程更新在真实网络下的下载、验签、切换与回滚。

## 附录 A. v1.0.0.0 / v1.0.0.1 历史验收记录（**已过期，仅存档**）

> 以下内容为 2026-11-19 至 11-21 首轮实机验收的过程证据。**不作为 1.0.0.44 的判定依据**，
> 其中若干结论已被后续版本推翻，逐条标注。

- 静态核对（A 节旧版）：5 个注册扩展、`IAppHost.TryGetService<T>()` 统一取服务、组件单行无写死字号 —— **仍成立**，已并入 A/B 节。
- 构建收敛记录：Release 从 20 → 14 → 9 → 0 错误的四轮修复（命名空间、宿主签名、XAML 前缀）—— 历史记录。
- 首版单测 **39/39**（`BellTimelineCalculator` 14、`RotationCalculator` 15、`DutyPersonParser` 10）—— 已被 549 项取代。
- 宿主依赖核对：`ClassIsland.Core/Shared`、`0Harmony`、`Avalonia.Base`、`CommunityToolkit.Mvvm` 均由宿主 2.1.0.1 提供；
  `ClassIsland.PluginSdk.dll` 是元包，插件程序集未直接引用 —— **该结论仍适用**，但版本号需按当时宿主复核。
- 实机修复 3 项：`SaveSettings` 可选参数匹配、启动瞬态状态误读、`FireDue` 历史事件重放（新增 `SeedStateFromHistory`）。
  第 2 项的实现方式已变更（见 D 节持续对账循环）。
- **环境说明已失效**：原文写「本机会话 bash 对中文路径会崩（`0xC0000409`），须用 WMI `Win32_Process.Create` 起进程」。
  2026-12-11 本轮全程在中文路径 `D:\工作区\projects\class-exland` 下直接执行 `dotnet build` / `dotnet test` / `git`，
  无崩溃，无需 WMI 绕行。
- 发版记录（v1.0.0.0）：CI run `44458193363` 全 11 步通过；Release 资产 `ClassExland.cipx` 238 472 B、
  `SHA256SUMS` 校验和 `e9eb77d4…9891` 下载后实测一致 —— 历史记录。
  CI 前三次失败根因是 Windows runner 上 Python 用 cp1252 输出中文抛 `UnicodeEncodeError`，
  已用 `PYTHONIOENCODING=utf-8` + `sys.stdout.reconfigure` 双保险修复 —— **该坑仍适用**。

## 附录 B. 修订本清单时实际读过的实现位置

`src/ClassExland/Plugin.cs:43-50`；`Features/Duty/Controls/DutyComponent.cs:83-127`；
`Features/Duty/DutyRegistration.cs:20-43`；`Features/Duty/DutyRulesetState.cs:1-26`；
`Features/Duty/Models/DutySettings.cs:16, 35-45, 229-254`；`Features/Duty/Services/DutyService.cs:82-115`；
`Features/Duty/Reminders/DutyReminderProvider.cs:203, 250`；`Features/Duty/Reminders/DutyReminderText.cs:13`；
`Features/Duty/Popups/DutyPopupCoordinator.cs:56-91`；`Features/Duty/Controls/DutyComponent.axaml:13-34`；
`Features/Bell/BellPrepPolicy.cs:13-77`；`Features/Bell/BellBreakPrepRule.cs:18-28`；
`Features/Bell/BellSettings.cs:701-702`；`Features/Bell/BuiltInBellSounds.cs:11-24`；
`Features/Bell/BellTimelineService.cs:394-401`；`Features/Layout/LayoutModule.cs:204-226, 380-393`；
`Features/Layout/Controls/CountdownComponent.cs:68-90`；`Features/Layout/Controls/RemoteStatusComponent.cs:111-113`；
`Features/Remote/RemoteStatusText.cs:1-23`；`Features/Remote/RemoteModels.cs:180-194`；
`Features/Remote/RemoteSyncDedup.cs:10-46`；`Features/Update/PluginUpdateRegistration.cs:14`；
`tests/ClassExland.Tests/DutyVisibilityTests.cs:1-19`；`tools/verify_classroom_config.py:295-315`。

配置侧实测对象：`D:\我的文档\教学喵喵包\ClassIsland-19|20\data\Config\ComponentLayouts\{Default,offclass}.json`、
`data\Config\Plugins\yibianhui.classexland\{duty.json,bell-options.json}`。
