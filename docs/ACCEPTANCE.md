# 验收清单（ClassExland 1.0.0.45）

> **修订说明（2026-12-11）**：本文件原为 v1.0.0.0 / 1.0.0.1 时代的清单，多处与 1.0.0.41–44 的实际行为不符。
> 最典型的一条：原「值日组件空数据显示『暂无安排』」在 1.0.0.44 已改为**无人时整块隐藏且整行一起收起**，
> 组件层不再有「暂无安排」占位。本次按代码重写，**每条都给出实现位置与验证方式**，不采信旧文档表述。
> 历史验收记录整体移入文末附录并标注过期（保留作过程证据，不再作为当前判定依据）。
>
> **第二轮修订（2026-12-11，1.0.0.45 代码修复后）**：本轮在 `feat/remote-plugin-update-20261201` 上落地
> 远程状态抖动根因修复、组件事件订阅泄漏、布局对账双驱动、`IsLastClass` 恒假、`bell.set` / `app.restart`、
> 配置读取缓存与批量落盘、改动备份保留上限等（逐条见 `CHANGELOG.md` 的 1.0.0.45 段）。
> 标注「1.0.0.45」的条目为本轮新增或改判项，**所有行号已按改动后的代码重新对齐**。
>
> 判定口径：
> - `[x]` = 本次或既往有**可复现证据**（单测 / 静态核对 / 配置校验脚本 / 实机日志），证据列写明来源；
> - `[ ]` = 行为已由代码确定，但**仍需教室实机确认**（涉及宿主渲染、Harmony、真实网络）。

## 0. 基线

| 项 | 值 |
|---|---|
| 代码基线 | `main` = `5af8c07`（已推送）；本清单的判定对象是 `feat/remote-plugin-update-20261201` 上 1.0.0.45 的开发提交（`7a97186` → `8f7f180` 第一轮修复 → 本次审查修复提交），**未推送、未发版** |
| 插件版本 | `1.0.0.45`：`src/ClassExland/ClassExland.csproj:10`、`src/ClassExland/manifest.yml:6`、`plugin-index.yml:6` 三处一致 |
| 宿主 | ClassIsland 2.1.0.1（插件 API `2.0.0.0`） |
| 构建工具链 | .NET SDK 8.0.427 |
| 两班配置权威副本 | `D:\我的文档\教学喵喵包\ClassIsland-19\|20\data`（不在 git） |

实测命令与结果：

```
# 2026-12-11 早，全新检出的合并结果（1.0.0.44 代码），无历史 bin/obj
dotnet build src/ClassExland/ClassExland.csproj -c Release  → 已成功生成，19 个警告 / 0 个错误
dotnet test ClassExland.sln -c Release                      → 失败 0，通过 549，跳过 0，总计 549

# 2026-12-11 晚，1.0.0.45 代码修复之后（本轮判定依据）
dotnet build src/ClassExland/ClassExland.csproj -c Release  → 已成功生成，19 个警告 / 0 个错误
dotnet test ClassExland.sln -c Release                      → 已通过! 失败 0，通过 604，跳过 0，总计 604
python -m unittest tests.test_verify_release_assets         → Ran 11 tests OK
python -m unittest tools.test_generate_plugin_update_manifest → Ran 9 tests OK
python tools/verify_classroom_config.py --root "D:/我的文档/教学喵喵包"  → "ok": true（19、20 两班，只读校验，未改配置）

# 2026-12-11 深夜，审查发现（P2-1/P2-2/P2-3 + 仓库卫生 + 两条建议）修完之后（发版前判定依据）
dotnet build src/ClassExland/ClassExland.csproj -c Release --no-incremental → 已成功生成，19 个警告 / 0 个错误
dotnet test ClassExland.sln -c Release                      → 已通过! 失败 0，通过 631，跳过 0，总计 631
python -m unittest tests.test_verify_release_assets         → Ran 11 tests OK
python -m unittest tools.test_generate_plugin_update_manifest → Ran 9 tests OK
python tools/verify_classroom_config.py --root "D:/我的文档/教学喵喵包"  → {"ok": true, rooms: 19 ok / 20 ok}

# 2026-12-11 深夜，第 2 轮独立审查新发现的 P2-1（复用收敛不得写回未应用的 version/head）+ P3-2 注释 + P3-3 文档订正之后
dotnet build src/ClassExland/ClassExland.csproj -c Release --no-incremental → 已成功生成，19 个警告 / 0 个错误
dotnet test ClassExland.sln -c Release                      → 已通过! 失败 0，通过 634，跳过 0，总计 634
python -m unittest tests.test_verify_release_assets         → Ran 11 tests in 0.407s OK
python -m unittest tools.test_generate_plugin_update_manifest → Ran 9 tests in 0.056s OK
python tools/verify_classroom_config.py --root "D:/我的文档/教学喵喵包"  → ok= true（rooms 19 ok / 20 ok，只读校验，未改配置）
# 反证（改回旧写法 → 测试失败）实测：--filter RemoteUploadReuseConvergence → 失败 4，通过 5，总计 9
#   轮询到新版本后待审抑制解除… → 「服务端版本已前进时仍抑制，等于本机永远拒绝应用云端快照」
#   轮询到新版本后待审抑制解除… → 「服务端版本已前进时仍抑制，等于本机永远拒绝应用云端快照」（第 266 行断言）
#   服务端已发布新版本时的复用… → Expected "h1"，Actual "h2"（LoadHead 被未应用的响应 head 污染）
#   复用收敛不刷新成功时间与已上传版本 → Expected "v1"，Actual "v2-preview"
#   上传侧reused分支只写指纹… → 找不到 SaveReusedPending(pendingId, hashes, contentHash)
#   还原后同一 filter 9/9 通过，全量回到 634 通过 / 0 失败。
```

1.0.0.45 构建产物：`src/ClassExland/cipx/ClassExland.cipx`（本轮实测约 3.25 MB，**只在本机生成，未上传、未发布**）。
包哈希**不作为验收依据**：zip 容器按条目写入文件时间戳，本地重建不产生同一份字节，见 A 节
「构建产物与包哈希」条目与下方「打包非确定性」说明块。

> **打包非确定性（2026-12-11 实测，写给后来人）**：同一份源码连做两次 `dotnet build --no-incremental`，
> 得到两个不同 MD5（`f540cbbd27b125bea5c9ba9c8a8c3399` / `84108d4ed2058e7ce8441fbdaa8ae8a6`），
> 与增量构建的 `f3d4b371c086ce70c633da819135ea03` 也不同，包体在 3,245,611 ↔ 3,245,645 字节之间浮动；
> 解开 cipx 看条目时间戳即可确认原因（`ClassExland.dll`、`ClassExland.deps.json` 等每个条都带构建时刻）。
> 质量组早前按已发布的 1.0.0.44 归档包核对，实测本机 MD5 为 `751edd2a…`（其 SHA256 与
> `docs/WORKLOG-20261205.md:132` 记录一致），与本仓库文档里出现过的 `0164978727…` 对不上，也是同一件事。
> **结论：包哈希只能取 CI 构建产物**——`.github/workflows/build.yml:77` 用 `md5sum ClassExland.cipx > MD5SUMS`、
> `:115-:122` 把同一个值写进 Release 正文的 `CLASSISLAND_PKG_MD5` 块，`tools/verify_release_assets.py:238-244`
> 再按「cipx ↔ MD5SUMS ↔ RELEASE_NOTES」三者互相核对；不要用本地构建的哈希去核对线上产物。

## A. 静态与构建（可自动化项本次全部复跑通过；唯一未勾选的是「构建产物与包哈希」，已改为说明性条目，见该条）

- [x] **8 个功能模块注册齐全**：`AddClassFlow` / `AddBell` / `AddDuty` / `AddLayout` / `AddRemoteSync` / `AddPluginUpdate` / `AddLucky` / `AddCommandBridge` —— `src/ClassExland/Plugin.cs:43-50`。
      *（原清单写「5 个注册扩展」已过时：ClassFlow、PluginUpdate、Lucky 为后续新增。）*
- [x] **版本三处一致**：`ClassExland.csproj:10`、`src/ClassExland/manifest.yml:6`、`plugin-index.yml:6` 均为 `1.0.0.45`；
      `python -m unittest tests.test_verify_release_assets`（11 项）通过，其中含「index 版本与包内 manifest 不一致时报错」的用例。
- [x] **源码无硬编码凭据与服务器地址**：本次全量 grep `src/` —— 域名/IP（`yibianhui.cn`、`154.201.`）0 命中，
      `token|secret|password|hmac = "<字面量>"` 0 命中，`ghp_`/`AKIA` 0 命中。服务器地址与令牌只来自 `remote.json`。
- [x] **单测规模与结果**：69 个测试文件、**634** 项通过（`dotnet test ClassExland.sln -c Release`，失败 0）。
      增长轨迹：合并基线 549 → 第一轮修复 604（64 文件）→ 审查轮修复 631（69 文件）→ 第 2 轮审查 P2-1 修复 634。
      覆盖 Bell / Duty / Layout / Remote / PluginUpdate / Lucky / ClassFlow / ConfigMerge / CLI 策略层。
      1.0.0.45 新增测试文件：`RemoteFingerprintScopeTests.cs`（指纹作用域与旧 11 键基线迁移）、
      `DutyRulesetMonitorTests.cs`、`ConfigStoreCacheTests.cs`、`HostRestartTargetTests.cs`、
      `LuckyPushedIdsTests.cs`、`BellSettingsBatchSaveTests.cs`、`ChangeBackupRetentionTests.cs`，
      另在 `BellTimelineCalculatorTests.cs`、`RemoteStatusComponentTests.cs`、`LoopbackWebHostTests.cs` 追加用例。
- [ ] **构建产物与包哈希**（改为说明性条目，不计入验收）：`Release` 构建尾部目标会自动生成
      `cipx/ClassExland.cipx` 并打印包内 MD5，但**本地构建不可复现**——上面「打包非确定性」块给了
      同源码两次 `--no-incremental` 得到不同 MD5 的实测证据。因此包哈希一律以 CI 产物为准：
      `.github/workflows/build.yml:77` 生成 `MD5SUMS`、`:115-:122` 写进 Release 正文的
      `CLASSISLAND_PKG_MD5` 块，发版后由 `python -m unittest tests.test_verify_release_assets`
      （按 `tools/verify_release_assets.py:238-244` 做 cipx ↔ MD5SUMS ↔ RELEASE_NOTES 三方核对）判定。
      原条目写的「1.0.0.44 合并基线 `0164978727…` → 1.0.0.45 `F62B1D18…`」是某一次本地构建的瞬时值，
      与已发布 1.0.0.44 归档包（MD5 `751edd2a…`、SHA256 `a0f1f1cd…`，见 `docs/WORKLOG-20261205.md:132`）
      对不上，已按要求撤销，不再作为勾选项。
- [x] **构建警告可解释**：19 条警告为 CS0618（宿主过时对话框 API）、CS8604（可空实参）、CS1998（缺 await）、
      Avalonia AVLN3001（XAML 无公共构造函数）；均为既有告警，不影响功能，**未新增**。

## B. 值日表（本清单的核心修订）

- [x] **单行渲染 + 超长省略**：`[时段] 项目：姓名 · 项目：姓名`，超过 `MaxItems` 追加 `…` ——
      `Features/Duty/Controls/DutyComponent.cs:139-155`。
- [x] **「无人」判定包含"时段存在但人员全为空白"**：
      `DutyRulesetMonitor.EvaluateHasPeople`（`Features/Duty/Services/DutyRulesetMonitor.cs:88-89`，纯函数）逐条检查
      `!string.IsNullOrWhiteSpace(person.Name)`；组件侧 `isEmpty = !hasPeople || 文本为空`（`DutyComponent.cs:157-158`）。
      1.0.0.45 起「无人」判定从组件里提出来，组件与规则集共用同一个函数，不会再各说各话。
- [x] **无人时整块隐藏（不再显示「暂无安排」）**：`DutyComponent.cs:161-167`（标题/徽标/正文/分隔点按 `isEmpty` 收起）
      + `DutyFeaturePolicy.ShouldRenderComponent`（`Features/Duty/Models/DutySettings.cs:247-248`）
      + `RootCard.IsVisible`（`DutyComponent.cs:169-176`）。
      单测：`tests/ClassExland.Tests/DutyVisibilityTests.cs:8-18`（无人隐藏 / 有人显示 / 编辑模式保留占位）。
- [x] **编辑模式保留占位以便拖拽布局**：`DutyFeaturePolicy.IsComponentVisible` 的 `isManagementMode` 早返回
      （`DutySettings.cs:240`）与 `ShouldRenderComponent` 的 `|| isManagementMode`。
- [x] **整行隐藏由宿主规则集承担**：插件注册规则 `yibianhui.duty.hasPerson`（显示名「值日有人」）——
      `Features/Duty/DutyRegistration.cs:24-26`；规则 id 常量与状态位 `Features/Duty/DutyRulesetState.cs:9-25`；
      **状态写入者是单例宿主服务 `DutyRulesetMonitor`，不再是组件实例**（1.0.0.45）：
      `Features/Duty/Services/DutyRulesetMonitor.cs:18`（实现 `IHostedService`）、`:67-82`（`Refresh()` 里
      状态真的变了才 `IRulesetService.NotifyStatusChanged()`，求值异常保持上一条状态）、`:91-94`（规则服务
      不可用时静默降级）；注册见 `DutyRegistration.cs:28-32`。原因：组件可能没被放进布局（那样规则永远没人维护），
      也可能换布局后留下仍被宿主事件持有的旧实例（谁最后写全局状态变成随机行为）。
      组件实例只负责自己的显示（`DutyComponent.cs:157`）。
      单测：`tests/ClassExland.Tests/DutyRulesetMonitorTests.cs`（10 项，含「值日组件不再维护全局规则集状态」
      与「订阅挂在 attach/detach、构造函数不再订阅宿主事件」两条源码核对）。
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
- [x] **组件事件订阅随 attach/detach 成对增删**（1.0.0.45）：倒计时 `Features/Layout/Controls/CountdownComponent.cs:36-48`、
      值日 `Features/Duty/Controls/DutyComponent.cs:42-53`，均改为「构造函数不订阅宿主事件、命名处理器 +
      `OnDetachedFromVisualTree` 退订」，写法对齐 `RemoteStatusComponent.cs:46-58`。
      宿主换布局时保留组件实例，以前每次切换都在宿主事件上再挂一个 lambda，旧实例被事件永久持有（泄漏 + 重复刷新）。
      单测：`DutyRulesetMonitorTests.cs`（`组件订阅挂在attach与detach且构造函数不再订阅宿主事件`）
      与 `RemoteStatusComponentTests.cs`。
- [ ] 编辑模式下组件可选中、拖拽后落盘（需实机）。

## C. 预备铃与铃声

- [x] **提前量单一策略源**：`Features/Bell/BellPrepPolicy.cs:13-77` —— `Off` / `Fixed`（`-1`=无预备铃）/
      `ByBreak`（默认 10 分钟→120 秒、15 分钟→180 秒，规则表 `BellBreakPrepRule.cs:18`）；
      午休（时长 ≥ `lunchBreakMinutes`，默认 60，或名称含关键词）、间操、显式时间窗、超出阈值 +5 分钟容差的长课间 → 无预备铃。
      默认关键词 `{午休, 间操}`（`BellPrepPolicy.cs:16`），可被 `bell-options.json` 覆盖；
      运行前已由 `python tools/verify_classroom_config.py` 对两班逐课节比对「期望提前量 = 实际提前量」，本次全绿。
- [x] **随机铃声默认关闭**：DTO 默认 `RandomBellSoundEnabled = false`（`Features/Bell/BellSettings.cs:752`），
      两班 `bell-options.json` 实测**没有**该键 → 运行时按默认关闭；开关与候选池在设置页
      （`BellSettingsPage.axaml.cs:68-69, 221-222`），候选池为空表示全部内置铃声。
- [x] **内置铃声 13 首**：`Features/Bell/BuiltInBellSounds.cs:11-24`（`我和我的祖国…书店女孩`）。
      *（旧交接文档写「12 首」是 1.0.0.39 的数量；`CHANGELOG.md:55` 记录 1.0.0.40 新增第 13 首「书店女孩」。）*
- [x] **`IsLastClass` 不再恒为 false**（1.0.0.45）：旧实现拿「最后一节课的开始时刻」后缀去
      `slotKey.EndsWith(...)`，而槽键格式是 `{layoutId}|{start}|{end}`（`BellProfileWriter.cs:210-211`），永远不命中。
      现在记录最后一节课的**完整槽键**并做相等比较：`Bell/BellTimelineCalculator.cs` 的纯函数
      `LastClassSlotId` / `IsLastClassSlot` + `BellTimelineService.cs:58, 320, 530`。
      **行为变化**：放学科段结束后宿主状态由「课间」变为「放学后」；布局目标不变
      （`LayoutPolicy` 对 `AfterSchool` 仍回落到课间布局），值日组件的 `ShowOnAfterSchool` 因此重新有意义。
      单测：`BellTimelineCalculatorTests.cs` 追加 4 项（含「旧实现的开始时刻后缀匹配永远为假」回归哨兵）。
- [x] **只含课间的作息不再抛异常**（1.0.0.45）：`BellTimelineCalculator.cs:83` 对空集合 `Max()` 会抛
      `InvalidOperationException`；改为 `DefaultIfEmpty` 语义（无上课段按 0 处理）。
      同时 `BellTimelineService.cs:251, 263, 332` 把「日期 + 签名」的提交挪到 `Build` 成功之后（`CommitSchedule`），
      避免异常被「签名没变」挡死、当天不再重试。单测：`BellTimelineCalculatorTests.只含课间的作息_没有最后一节课且不抛异常`。
- [x] **设置页一次保存只落盘一次**（1.0.0.45）：`BellSettings.BeginBatch()` / `BatchScope`
      （`Features/Bell/BellSettings.cs:535-570`）+ `BellSettingsPage.axaml.cs:203-242`
      （`var batch = _settings.BeginBatch();` → 23 项赋值 → `finally { batch.Dispose(); }` → 之后才
      `InvalidateSchedule()`）。以前一次「保存」在 UI 线程同步写 3~6 遍文件。
      单测：`BellSettingsBatchSaveTests.cs`（5 项，含嵌套作用域与「无变化不写文件」）。
- [x] **「启动补发窗口」已停用并在 UI/文档标注**（1.0.0.45）：`BellSettingsPage.axaml:29-30` 置灰 + 说明；
      `MakeupWindowSeconds` 字段与配置兼容保留（代码内已无 `FireMakeup` / `FindMakeup` 调用点，1.0.0.22 移除）。
      **兼容性回归测试（1.0.0.45 审查建议）**：`tests/ClassExland.Tests/DeprecatedSettingCompatTests.cs`
      用 19/20 班真实 JSON 形态（PascalCase 键，`JsonSerializerOptions` 未开大小写不敏感）钉住
      「读旧值 → 保存 → 值不变」的往返（900 与自定义 1234），以及「字段缺失取默认 1800、多余未知字段不影响读取」。
      将来有人删字段会被这里拦住，而不是等教室现场发现配置被重置。
- [ ] 预备铃静音、19 班开启「晴天」提示音、10 分钟课间也播：需实机在铃点时刻确认。
- [ ] 放学科段结束后宿主进入「放学后」的实际观感（布局不变，但其他订阅宿主状态的插件/自动化可能受影响）：需实机。

## D. 界面自动切换与组件位置

- [x] **启动不再依赖一次性延时，且只有一条对账驱动**（1.0.0.45 收紧）：`LayoutModule.StartAsync`
      （`Features/Layout/LayoutModule.cs:210-246`）宿主 `PostMainTimerTicked` **确实挂上**后只做一次
      `ReconcileOnceAsync`（`:427-438`）；**只有没挂上**（`!_tickAttached`，`:230`）才启动
      1 秒兜底循环 `ReconcileUntilStoppedAsync`（`:440+`）。
      此前两条路径同时在跑，同一拍被 reconcile 两次（反射订阅在 `:278-299`，tick 处理在 `:329`）。
- [x] **主计时器挂接失败有真兜底**（1.0.0.45 审查 P2-1 修复）：判定条件从「反射拿到的事件对象是否为 null」
      改为「是否真的挂上」——新增 `_tickAttached`（`LayoutModule.cs:29`），挂接动作抽成
      `TryAttachMainTimer`（`:307-327`）并整体 try/catch：`Delegate.CreateDelegate` / `AddEventHandler` 抛异常
      （宿主签名变更、拒绝订阅）时把 `_mainTimerEvent`/`_mainTimerDelegate` 一并清空、置
      `_tickAttached=false`、只记一条 Warn，**异常不外抛**。原实现先赋 `_mainTimerEvent` 再 `AddEventHandler`，
      一旦挂接抛异常就冒到 `StartAsync` 的 catch（旧 `:235-238` 记 Error 后直接返回），于是
      `_stopCts` 没建、兜底循环和启动对账都没跑，而旧判据 `if (_mainTimerEvent is null)` 看到的仍是
      「事件对象非 null」→ 不进兜底分支，
      布局只剩铃声/虚拟状态事件驱动，失去每秒纠偏——正是审查说的「事件对象存在但委托没挂上」。
      `StartAsync:230` 与 `StopAsync:254` 都改读 `_tickAttached`（并在 `:260` 复位），
      `:219` 的日志直接显示「主计时器已挂接=True/False」，不再拿事件对象的存在冒充挂接成功。
      兜底循环 `ReconcileUntilStoppedAsync:440-464` 早就是逐轮 try/catch（单轮对账失败只 Warn 后继续，`:447-455`），
      缺的只是「进不进这个循环」的判据，本次补齐。
      单测：`tests/ClassExland.Tests/LayoutReconcileDriverTests.cs`（6 项），其中
      `事件对象存在但没挂上_仍然必须启动兜底循环` 直接钉住原缺陷：宿主事件正常返回但 add 访问器抛异常时，
      `StartAsync` 之后 `IBellTimeline.VirtualState` 必须真的被轮询过；把判据改回 `if (_mainTimerEvent is null)` 这条即失败
      （已实跑验证）。其余 5 项覆盖：挂接异常清空字段并报告未挂上、挂接成功确实收到宿主 tick、
      未挂上时 `StartAsync` 启动兜底循环、已挂上时不叠加兜底循环、订阅过程自身不向外抛异常。
      静态核对：`ConfigStoreCacheTests.布局对账_宿主tick可用时不再叠加一秒兜底循环`（钉住判据与 `TryAttachMainTimer` 的 catch/清字段）。
      *（v1.0.0.1 记录的「延后 1.5 s 再应用初始状态」机制已被对账取代。）*
- [x] **按历史时点推导当前状态**，避免启动重放整上午的提醒与铃声：`Features/Bell/BellTimelineService.cs:403, 410`。
- [x] **整课节倒计时全时段普适**：只认物理 `CurrentSegment`（虚拟状态可能停留在已结束课节），
      无正在进行的课节/课间时不占位，编辑模式保留占位 —— `Features/Layout/Controls/CountdownComponent.cs:117-140`，
      策略函数 `CountdownComponentPolicy.ShouldShow`（恒 `true`，`:152-156`）与 `Resolve`（`:158+`）。
- [x] **「放学后显示『已放学』」已停用并置灰**（1.0.0.45）：`Layout/Controls/CountdownComponentSettings.cs:21-34`
      保留字段（旧 `layout.json` 照旧可读，不删数据），设置页
      `CountdownComponentSettingsControl.axaml:16-19` 显示「（已停用）」+ 原因说明。
      **兼容性回归测试（1.0.0.45 审查建议）**：`DeprecatedSettingCompatTests` 直接按教室
      `ComponentLayouts/*.json` 里的真实节点形态 `{"Title":"剩余","ShowAfterSchool":true,"IsActive":false}`
      （`IsActive` 是宿主注入的未知成员）反序列化，断言不抛、`ShowAfterSchool` 读回 true，
      并断言 `CountdownComponentPolicy.ShouldShow` 不再受该字段影响（21:30 与管理模式都照常显示）。
- [x] **每秒读取的配置带 mtime+长度缓存并返回副本**（1.0.0.45）：`Layout/LayoutConfig.cs:53`（`Clone`）、
      `:182-230`（`LayoutConfigStore` 缓存 + `TrySave` 失效）；`Lucky/LuckyConfig.cs:55`、`:109-160`。
      照搬 `Features/ClassFlow/ClassFlowSettings.cs:131-158` 的既有模式，不改语义。
      返回副本是必须的：调用方（设置页校验、对账）会就地改对象，共享缓存会让脏值直接生效。
      单测：`ConfigStoreCacheTests.cs`（外部改写立即生效、副本隔离、保存后立即可读、损坏配置不留坏缓存）。
      > 复核附带发现：`LayoutConfigStore` / `LuckyConfigStore` 的 `JsonSerializerOptions` 没有开
      > `PropertyNameCaseInsensitive`，字段名按 C# 属性 **PascalCase** 落盘，手改配置时写成小驼峰会被忽略。
- [x] **幸运摇人关闭时不再每秒读盘**（1.0.0.45）：`Lucky/LuckyBroadcastService.cs` 的 `LoadCfgForTick()`
      在 `Enabled=false` 时按 `DisabledRecheckSeconds = 2` 秒节流，开启时保持每拍读（远程开关要即时生效）。
      静态核对：`ConfigStoreCacheTests.幸运摇人关闭时不每秒读盘且轮询走节流入口`。
- [x] **远程状态组件位置**：上课/下课布局第一行顶层右对齐（`HorizontalAlignment=2`）、固定宽度 80；
      由 `tools/verify_classroom_config.py:294-304` 断言，实测两班 `Default.json`/`offclass.json` 均命中。
- [ ] 上课小界面 / 下课完整界面切换、拖堂顺延：需实机（历史日志证据见附录 A）。

## E. 远程同步状态显示

> 1.0.0.44 之前本节只记展示层事实。**根因已在 1.0.0.45 定位并修复**（指纹作用域与 core 同步开关不一致 +
> 后台轮询把状态写成「同步中」+ `UpdateAvailable` 借用「同步中」文案），逐条见下方标记与 `CHANGELOG.md`。
> 现场观感仍需实机复核（见 H 节第 5 条）。

- [x] **状态枚举 8 值**：`SyncState { Disabled, Idle, Syncing, UpToDate, UpdateAvailable, Failed, Uploaded, Pending }`
      —— `Features/Remote/RemoteModels.cs:180-191`。
- [x] **文案映射（6 种显示）**：`Features/Remote/RemoteStatusText.cs:14-24` ——
      `Syncing`→「同步中」、**`UpdateAvailable`→「↑ 新版本」（1.0.0.45 起不再借用「同步中」）**、
      `Pending`→「待审」、`Failed`→「失败」、`Uploaded`/`UpToDate`→「已同步」、`Disabled`→「已停用」、其余→「已同步」。
      组件取值入口 `RemoteStatusComponent.cs:143`（`_remote?.Status.SyncState ?? SyncState.Idle`）。
      *（原清单只写四种，缺「已停用」。）*
- [x] **本地指纹按 `EnableCoreConfigSync` 收窄**（1.0.0.45，抖动根因）：
      `Remote/RemoteLocalSnapshot.cs:31-41`（`core:` 前缀与判定）、`:53`（`HashAll(paths, includeCore)`，
      **显式参数、无默认值**）、`:69`（`Restrict`）、`:80`（`IsDirtyInScope`）、`:132`（`AllLocalPaths`）、
      `:152`（`FingerprintStamp`）；5 个生产调用点全部传 `cfg.EnableCoreConfigSync`
      （`RemoteSyncModule.cs:460, 505, 877`、`RemoteSyncModule.Upload.cs:112, 194`），
      `SafeConfigWriter.cs:97` 仍按全量取路径。
      以前基线里恒含 `core:Settings.json` / `core:profiles/*` / `core:layouts/*`，上传却不带 core，
      于是 `EnableCoreConfigSync=false`（两班默认）时每拍都算出「有差异」。
- [x] **旧 11 键基线一次性迁移、待审抑制语义不丢**（1.0.0.45）：`Remote/RemoteStateStore.cs:310`
      （`MigrateFingerprintScope(includeCore)`）只在「该字段的合并哈希等于旧基线哈希」时才改写
      `PendingUploadHash` / `LastUploadedHash` / `LastUploadAttemptHash`，入口 `RemoteSyncModule.cs:100-102`。
      因此升级后首次轮询既不会误报「4 个 core 键被删除」触发上传，也不会让云端覆盖本地。
      单测：`tests/ClassExland.Tests/RemoteFingerprintScopeTests.cs`（8 项，含用 11 键旧状态构造的升级场景）。
- [x] **后台轮询不再驱动「同步中」+ 状态文字驻留 12 秒**（1.0.0.45）：`RemoteSyncModule.SyncTickAsync`
      不再置/清 `_busy`（只有手动同步才显示同步中）；`RemoteStatusText.cs:30-31`（`IsTransient`）+
      `RemoteStatusDwell`（`:39+`）+ 组件 `RemoteStatusComponent.cs:19`（`TextDwell = 12 s`）、`:24`、`:144-146`：
      瞬时状态要连续保持 12 秒才上屏，稳定状态（待审/失败/已同步）立即生效，真实故障不会被延迟隐藏。
      单测：`RemoteStatusComponentTests.cs`、`RemoteStatusDedupTests.cs`。
- [x] **服务器复用同一条待审记录时状态收敛**（1.0.0.45，审查 P2-3 修订 + 第 2 轮审查 P2-1 收敛口径）：
      `Remote/RemoteSyncDedup.cs:72`（`ReusedPendingRecord`）+ `RemoteSyncModule.Upload.cs:362-375` —— HTTP 202 且
      `pendingId` 与已知一致（持久化在 `remote-state.json`，`RemoteStateStore.MarkPendingUpload:310` /
      `LoadPendingUploadId`）时，**不再只 return**：调用 `RemoteStateStore.SaveReusedPending`（`RemoteStateStore.cs:175`）
      把本次指纹写入 `LocalHashes` / `LastUploadedHash` / `PendingUploadHash` 与 `PendingUploadId`，随后照常返回、
      只记一条 `upload-pending-reuse` 审计（`:372`）。
      **只写指纹，绝不写响应里的 version/head**（P2-1 选「完全不写」这一档：方法签名里就没有 `head`/`version`
      两个参数，改回去会编译不过，比「相等才写」更防回归）。202 响应带回来的 `responseVersion` / `result.Head`
      是服务端当时的值、本机一份都没应用过，写进状态有两个具体后果：① `HeadHash` 是三方合并基线的取值
      （`RemoteSyncModule.cs:661` `_mergeBase.Load(_state.LoadHead())`）和上传体 `@base` 的取值
      （`RemoteSyncModule.Upload.cs:303`），而那份 head 的原文从没进过 `_mergeBase`（只有应用成功时的
      `SaveApplied:733` 会 `Save`），基线退化成「哈希未变则采用远端」，`@base` 又让服务端在 base 命中时按
      fast-forward 直接发布本机快照、把别人已发布的改动回退掉；② `ServerVersion` 被提前改成响应值后，
      `pendingVersion == LoadServerVersion()` 恒成立，本机从此拒绝应用云端快照。
      刻意**不动** `LastUploadAt` / `LastSuccessfulUploadAt` / `LastUploadedVersion`，也**不发通知**——
      云端还没审核，「上次成功同步时间」不能被一次复用刷掉（否则现场看到「刚刚同步过」而实际仍在待审）。
      待审抑制口径（必须不被这次收敛破坏）：判定条件抽成纯函数 `RemoteUploadDedup.SuppressesCloudApply:58`
      （`pendingHash` 非空 && `pendingHash == contentHash` && `pendingVersion == LoadServerVersion()`，
      唯一使用点 `RemoteSyncModule.cs:514`，手动同步与后台轮询都走 `SyncOnceAsync` 所以共用同一条判定）。
      收敛写入只吃「指纹 + pendingId」，`Decide` 的 `AlreadyPending` 也只比 `pendingHash == contentHash`
      （`RemoteSyncDedup.cs:36`），所以抑制照旧成立；等服务端版本被 `SavePolled`（`RemoteSyncModule.cs:875`）
      推进后抑制自动解除，本机照常应用云端快照——这是「安全放弃抑制、按云端为准」，不是错误覆盖：
      此时待审那份内容已经落在本机文件里，且合并基线仍是本机真正应用过的 head。
      根因：`RemoteLocalSnapshot.HashAll`（`RemoteLocalSnapshot.cs:53`）给空白配置文件也记指纹，
      而上传集合在 `ReadAll:176-186` 跳过 `IsNullOrWhiteSpace` 的文件，
      于是「指纹集合 ⊃ 上传集合」→ 内容哈希永远追不上基线 → 每 5 分钟冷却一过就重复 POST、被服务端复用（即用户看到的抖动）。
      单测：`tests/ClassExland.Tests/RemoteUploadReuseConvergenceTests.cs`（**9 项**）。其中
      `空白配置造成指纹集合与上传集合不一致` 直接钉住两个集合的差异；
      `复用前的旧状态会再次判脏并再次POST_缺陷复现` 按「复用分支只 return」留在磁盘上的那份状态断言第二轮
      `IsDirtyInScope=true` 且 `Decide=None`（节流窗口已过、待审指纹又不是这一份）→ 会再 POST、再被复用；
      `复用后写入基线_第二次轮询不判脏也不再上传` 断言收敛后 `IsDirtyInScope=false` 且 `Decide=AlreadyPending`
      （待审抑制优先于 5 分钟节流），并保留反向断言：内容真的再变一次时 `Decide=None`，抑制不会把新改动挡死；
      `复用收敛不刷新成功时间与已上传版本` 断言两段时间戳与 `LastUploadedVersion` 都不前进，且待审记录登记的版本
      仍是**创建这条 pending 时**的 `v1`（不是复用响应带回来的值）；`复用收敛的空指纹与空内容不写盘` 守住写入前置校验；
      `服务端已发布新版本时的复用_不把未应用的head写进合并基线`（P2-1 新增）构造「待审创建于 v1/h1、复用响应带回
      未应用的 v2/`v2-preview`」，断言 `LoadHead()` 仍是 h1、`LoadServerVersion()` 仍是 v1、待审版本仍是 v1，
      同时收敛仍达成（不判脏 + `Decide=AlreadyPending`）——即「不写未应用的 head」不等于「退回不收敛」；
      `轮询到新版本后待审抑制解除_本机照常应用云端快照`（P2-1 新增）先断复用后抑制成立，再 `SavePolled("v2","e2","h2")`，
      断言抑制解除且基线仍是 h1（`SavePolled:195` 只推进展示用的 `ServerHead`，不动已应用基线 `HeadHash`）；
      `待审抑制判定的三个条件缺一不可`（P2-1 新增）覆盖无待审、内容已变、服务端已前进、大小写四种不抑制形状；
      最后一项 `上传侧reused分支只写指纹_不传未应用的head与版本` 是源码守卫：取 `if (reused)` 到正常 202 分支
      `result.UploadedAt = DateTimeOffset.Now;` 之间的代码，要求出现 `SaveReusedPending(pendingId, hashes, contentHash)`，
      且**不得**出现 `SaveReusedPending(result.Head` / `SaveReusedPending(responseVersion` / `SaveUploaded(` /
      `SavePolled(` / `MarkPendingUpload(` / `ClearPendingUpload(` / `NotifySyncCompleted(` / `result.UploadedAt`；
      再切出 `SaveReusedPending` 方法体断言不含 `doc.HeadHash` / `doc.ServerHead` / `doc.ServerVersion` /
      `doc.PendingServerVersion` 四个写入，钉住「收敛但不发通知、不刷新成功时间、不采纳未应用的版本」的约定。
      **反证已实跑**：把签名、四个字段写入和调用点原样改回旧写法（`SaveReusedPending(result.Head, responseVersion, …)`）后
      重跑该文件，4 项按预期失败——`轮询到新版本后待审抑制解除…` 报「服务端版本已前进时仍抑制，等于本机永远拒绝应用
      云端快照」（旧写法把 `ServerVersion` 提前写成响应里的 v2，轮询到 v2 后抑制条件恒成立）、
      `服务端已发布新版本时的复用…` 报 Expected `"h1"` / Actual `"h2"`（`LoadHead` 即合并基线与 `@base` 的取值被污染）、
      `复用收敛不刷新成功时间与已上传版本` 报 Expected `"v1"` / Actual `"v2-preview"`、源码守卫报找不到
      `SaveReusedPending(pendingId, hashes, contentHash)`；随后从备份完整还原，该文件 9 项与全量 634 项恢复全绿。
      **未做**：没有真 HTTP 往返的端到端测试——`RemoteEndpoints.Add` 只收 HTTPS，本机 `HttpListener` 桩
      进不了上传路径，`RemoteNotificationService` 又是 `sealed`，所以按「状态层 + 模块实际使用的两个谓词
      （`IsDirtyInScope`、`RemoteUploadDedup.Decide`）+ `SuppressesCloudApply` + 源码守卫」证明，需实机复核上传频次回落。
      服务端 `upload.php:183` 的 fast-forward 分支本轮**没有本地副本可核对**（快照里不含该文件），
      该风险按审查结论采信并规避，未独立验证。
- [x] **状态文件里集合为 null 不再让同步停摆**（1.0.0.45，审查 P2-2 修复）：合法 JSON 把
      `LocalHashes`/`AppliedCommandIds`/`ConflictFiles` 写成 `null` 是真实输入（人工改过、别的工具产出、
      旧版本字段缺省）。`System.Text.Json` 会反序列化成 null 集合，而 `StateDoc.Clone()` 原先直接
      `new Dictionary<>(null)` → `ArgumentNullException` 在 `ReadUnsafe` 的 catch 里**再抛一次**，
      异常逃出读取路径，整个远程同步不可用。现在 `ReadUnsafe:437-481` 反序列化后立即
      `doc.NormalizeCollections()`（`StateDoc.NormalizeCollections:555`，`??= new(...)`），
      `Clone:541` 也改为逐字段判空（含 `CloneHashes`），catch 里再套一层 try——
      回退快照本身失败就置 `_readFailed` 返回 null，**绝不把异常抛给调用方**。
      单测：`RemoteStateNullCollectionsTests.cs`（5 项）：读取不抛且状态可用、迁移与写入照常并补齐空集合
      （回读文本确认写出的是 `"LocalHashes": {}`）、**先读 null 集合再损坏文件仍能回退到上一次成功快照**
      （这条同时证明 P2-2 没有把 1.0.0.45 的快照回退机制打掉）、空对象/缺字段 JSON 同样可用、
      待审抑制在 null 集合文件上仍然生效。把 `NormalizeCollections` 调用去掉，5 项全部以
      `ArgumentNullException` 失败（已实跑验证，是真正的缺陷复现）。
- [x] **状态文件读失败不再伪装成「无变化」**（1.0.0.45）：`RemoteStateStore.cs:437-481`（`ReadUnsafe`
      记住最后一次成功的文档 `Snapshot()`（`:41`）并按 mtime+长度缓存；读失败返回上一份并置
      `LastReadFailed`）、`RemoteModels.cs:220`（`StateReadFailed`）、
      `RemoteSyncModule.cs:217`（`BuildStatus` 单次读取）、`:273`、`:317`（显示「状态读取失败」）。
      `BuildStatus` 原先每 5 秒在 UI 线程做 8 次读 + 11 个文件哈希，现在一次读取 + 预计算指纹。
- [x] **轮询的 `needApply` 应用成功后清除**（1.0.0.45）：`RemoteSyncModule.Upload.cs:118-131` ——
      应用结果 `ok` 且服务端版本已落地后把 `poll.NeedApply = false`，不再每拍重复走应用分支。
- [x] **公开状态不含凭据与配置原文**：`RemoteModels.cs:193` 起 `RemotePublicStatus` 的注释与字段集合。
- [x] **上传节流跳过原因可枚举**：`Features/Remote/RemoteSyncDedup.cs:10-46`（`UploadedThrottled` / `AttemptThrottled`）。
- [x] **改动备份不再无界增长**（1.0.0.45）：`Remote/ConfigDiffBackup.cs:150`（`KeepChangeBackups = 20`）、
      `:184`（`PruneChangeBackups`，按目录名倒序保留最新 N 个、逐个 try/catch）、`:176`（`BackupChanges` 末尾调用）。
      19 班机上原先已积到 114 个 `Backups/changes/<stamp>/` 目录 / 24 MB。
      单测：`ChangeBackupRetentionTests.cs`（5 项）。
- [x] **`audit.log` 不再有界增长**（1.0.0.45，审查建议）：新增 `Infra/AuditLogCapacity.cs`
      （`MaxBytes = 512 KiB` `:21`、`KeepGenerations = 1` `:24`、`TrimIfNeeded:30`、`Rotate:46`），
      两个写同一份 `audit.log` 的入口在追加前先轮转：`Remote/RemoteAuditLogger.cs:31`、
      `Bridge/CommandAudit.cs:38`。19 班实测该文件已长到 1,842,830 字节 / 7,631 行，待审期间每轮询还会各写
      一行 `apply-skip-pending`；超限后旧内容移到 `audit.log.1`（保留 1 代，超出即丢），只留最新一段。
      `audit.log` 不在 `RemoteLocalSnapshot.FileNames` 白名单与 `AllLocalPaths` 内，轮转它不会判脏、不会触发上传
      ——这条有单测钉住，防止以后有人把审计日志加进同步范围后引发新的抖动。
      单测：`AuditLogCapacityTests.cs`（6 项：未超上限不动文件、超限轮转一代、反复轮转总量恒定、
      远程审计写满后继续记录、缺失/不可写路径静默跳过、审计日志不参与指纹与备份集合、桥接侧同一入口的源码守卫）。
      *（附带核实一处审查输入与仓库不符：`apply-skip-pending` 并非 1.0.0.45 新增，
      `git log -S` 指向 `6eacfa2`（1.0.0.26，2026-12 晚），因此本次只加容量上限，不改这条审计行的语义——
      它是待审期间「本机确实收到过指令但按规则没应用」的唯一现场证据。）*
- [ ] 断网重试、验签失败回滚、白名单拒写：需实机或专用演练。

## F. 插件自身远程更新

- [x] 注册入口 `Features/Update/PluginUpdateRegistration.cs:14`（`Plugin.cs:48` 调用）；
      端点与环境解析 `PluginUpdateEndpoints.cs` / `PluginUpdateEnvironment.cs`。
- [x] 落盘切换在插件外进程完成：`src/ClassExland.Updater/`（`StagedUpdate.cs`、`UpdateDirectorySwitcher.cs`、
      `UpdateState.cs`、`UpdateWindowPolicy.cs`），避免插件自身替换被占用文件。
- [x] **更新状态落盘写的是入参快照**（1.0.0.45）：`Features/Update/PluginUpdateService.cs:502-530` ——
      `Persist(PluginUpdateState state)` 原先忽略参数、把内存 `_state` 写出去（并发下会落出不一致快照，
      外部更新器读到的阶段可能与实际不符）；现在锁内 `state.Clone()`（`src/ClassExland.Updater/UpdateState.cs:22-35`）
      出快照、**磁盘写移出 `_statusGate`**，只有失败回写状态才拿锁。`PersistLocked()` 保留给已持锁路径。
- [x] 单测覆盖：`PluginUpdate{Protocol,Service,State,Command,Registration,Updater,Window}Tests.cs` 等 8 个测试文件；
      通道清单生成 `tools/generate_plugin_update_manifest.py` + `tools/test_generate_plugin_update_manifest.py`。
- [ ] 教室机在真实网络下的长时稳定性：未压测（见 `docs/HANDOVER-20261211.md` 第 10 节 P4）。

## G. 运维 CLI、桥接与配置安全

- [x] 命令清单与语义见 `docs/CLI.md`；写命令默认 dry-run、需 `--yes` 落盘（历史实测见附录 A）。
      桥接 HTTP 侧同样：预览要 `dryRun=true`，高危命令要 `confirm=yes`（`LoopbackWebHostTests.cs` 覆盖）。
- [x] 配置写入有守护：`SafeConfigFileWriterTests.cs`、`HostConfigWriteGuardTests.cs`、`ConfigSnapshotGuardTests.cs`。
- [x] **`bell.set` 对已存在但被关闭的槽位一并置 `enabled=true`**（1.0.0.45）：
      `Features/Bridge/CommandDispatcher.Write.cs:64-70`（真值写入）与 `:47-56`（预览保持一致，
      预览对象也带 `enabled`）。单测：`LoopbackWebHostTests.BellSet_对已存在但被关闭的槽位一并置为启用`
      —— 先播种 `enabled:false` 的槽位，预览再应用，断言磁盘上 `prepSeconds=150` 且 `enabled=true`。
- [x] **`app.restart` 不再重启错对象**（1.0.0.45）：新增 `Features/Bridge/HostRestartTarget.cs:14-70`
      （`Resolve` 优先同目录 `ClassIsland.exe`，`dotnet` 宿主则用 `argv[1]` 的 dll + 原参数；
      定位不到返回 `null`），`CommandDispatcher.Host.cs` 的 `WriteAppRestartAsync` 在**预览之前**解析、
      解析失败直接返回「无法确定宿主启动方式…已拒绝重启以免教室黑屏」，不再用裸 `ProcessPath`。
      旧的 `ResolveHostExecutable()` 已删除。单测：`HostRestartTargetTests.cs`（7 项）。
- [x] **幸运摇人推送去重不再自我清空**（1.0.0.45）：`Features/Lucky/LuckyPushedIds.cs:9-25`
      （`HashSet` + `Queue` 的有界 FIFO，`Register` 只在真重复时返回 false）替换原先
      「`Add` 后 `Count > 200` 就 `Clear()`」—— 那会把刚加入的 id 一起清掉，导致同一次抽选可被重复广播。
      接入点 `LuckyBroadcastService.cs` 的 `PushAsync`。单测：`LuckyPushedIdsTests.cs`（5 项）。

## H. 仍需教室实机确认（本轮不能替代）

1. 值日「无人整行收起」在两班的实际观感（尤其 `Groups[].Mode` 组合语义与宿主规则求值时机）。
2. 编辑模式选中/拖拽组件、布局切换后配置落盘。
3. 预备铃静音 + 19 班「晴天」提示音在铃点是否按预期播放（含 10 分钟课间）。
4. 下课延迟 120 秒弹窗、15 秒自动关闭、不重复排队。
5. 远程状态文字在上下课切换时的稳定性：根因与修复已落地（E 节 1.0.0.45 三条），
   **仍需两班实机连续观察一个教学日**，确认「待审 ↔ 同步中」不再无端跳变、驻留 12 秒不影响真实状态上屏。
6. **升级瞬间的行为核对**：把 19/20 班机上的旧 `remote-state.json`（11 键含 `core:*`）换成 1.0.0.45 后，
   首次轮询应当既不触发上传、也不让云端覆盖本地，且原有待审抑制仍在（单测已构造该场景，实机需复核）。
7. **放学科段后宿主状态变为「放学后」**：`IsLastClass` 修好后这条路径首次真正生效，
   需确认两班布局、值日弹窗与其他订阅宿主状态的插件没有异常。
8. 插件远程更新在真实网络下的下载、验签、切换与回滚（含 1.0.0.45 的状态快照落盘）。
9. `app.restart` 在两种启动方式下（同目录 exe / `dotnet ClassIsland.dll`）的真实重启效果——
   本机只能验证命令与解析，不能验证教室端恢复显示。
10. **上传频次回落的实机核对**：E 节「复用收敛」那条在单测里证明了「不判脏 + `Decide=AlreadyPending`」，
    但没有真 HTTP 往返（见该条「未做」）。1.0.0.45 装上后需回看 `audit.log` 里
    `upload-pending` / `upload-pending-reuse` 的条数是否随冷却窗口停止线性增长，以及管理页待审队列
    是否不再新增同内容候选。

## I. 已知遗留（第 2 轮审查明确不在本轮处理）

1. **`AuditLogCapacity` 的轮转竞态（审查 P3-1）**：`audit.log` 有两个写入方
   （`RemoteAuditLogger.cs:31`、`Bridge/CommandAudit.cs:38`），各自持**独立锁**调用 `TrimIfNeeded`，
   极端时序下（A 判完超限、B 已把 `audit.log` 移走）A 的 `File.Move` 会失败并被自己的 catch 吞掉；
   反向交错则是后进入 `Rotate` 的一方先 `File.Delete(audit.log.1)` 把对方刚轮转出去的那代历史删掉。
   两种交错都**最坏丢一代轮转记录**（约 512 KiB 历史），不会崩溃、不会影响同步与命令主流程，
   当前文件仍会重新开始追加。修法是在 `AuditLogCapacity` 内部加进程级锁
   让两个写入方串行，属独立改动，本轮按审查结论**只做记录**，与 P3-1 一起留给下一轮。
2. **复用分支缺端到端 HTTP 测试（审查「测试 P3」）**：补这条需要一个可注入的传输层接缝
   （`RemoteHttpClient(cfg)` 现在自己造 `HttpClient`，`RemoteNotificationService` 是 `sealed`），
   属架构改动而非缺陷修复，本轮按审查结论不做；当前的证明层级见 E 节该条。
3. **git 历史里的既存 PII**：19 班真实学生姓名仍存在于 `main` 与 `feat` 的既有提交（`CHANGELOG.md`、
   `docs/PROGRESS.md`、`docs/HANDOVER-20261128.md` 的旧版本）。工作区与本轮提交已脱敏，
   彻底清除要 `filter-repo` 重写历史 + 强推，属破坏性/发布操作，**未执行、未请求授权**，等用户定调
   （详见 `docs/PRIVACY-SCAN-20261211.md` 第 3 节）。
4. **服务端 `upload.php` 的 fast-forward 分支未独立核实**：本地只有管理页快照，没有该文件副本，
   因此「base 命中即发布本机快照」按审查结论采信并规避（不写未应用的 head），未拿到一手证据。

## 附录 A. v1.0.0.0 / v1.0.0.1 历史验收记录（**已过期，仅存档**）

> 以下内容为 2026-11-19 至 11-21 首轮实机验收的过程证据。**不作为 1.0.0.45 的判定依据**，
> 其中若干结论已被后续版本推翻，逐条标注。

- 静态核对（A 节旧版）：5 个注册扩展、`IAppHost.TryGetService<T>()` 统一取服务、组件单行无写死字号 —— **仍成立**，已并入 A/B 节。
- 构建收敛记录：Release 从 20 → 14 → 9 → 0 错误的四轮修复（命名空间、宿主签名、XAML 前缀）—— 历史记录。
- 首版单测 **39/39**（`BellTimelineCalculator` 14、`RotationCalculator` 15、`DutyPersonParser` 10）
  —— 已被 1.0.0.44 的 549 项、1.0.0.45 的 604 项取代。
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

> 1.0.0.45 第四轮修订（第 2 轮独立审查 P2-1/P3-2/P3-3）额外读过：`Features/Remote/RemoteStateStore.cs` 的
> `SaveUploaded:126` / `SavePolled:195` / `SaveReusedPending:175` / `MarkPendingUpload:310` / `ClearPendingUpload` /
> `LoadHead:62` / `LoadServerVersion:397` / `LoadPendingUpload:301`（确认 `HeadHash` 只在「上传成功」与「应用成功」
> 两处写入、`SavePolled` 只写 `ServerHead` 不写 `HeadHash`）、`Features/Remote/RemoteSyncModule.cs:661`（合并基线取
> `_state.LoadHead()`）与 `:733-734`（`SaveApplied` + `_mergeBase.Save` 成对出现）、`:510-516`（抑制判定的唯一使用点）、
> `RemoteSyncModule.Upload.cs:303`（上传体 `@base`）、`:340-384`（202 解析 → reused 分支 → 正常分支）、
> `RemoteSyncDedup.cs` 的 `Decide`（`AlreadyPending:36` 只比 `pendingHash == contentHash`，不看 version/head，
> 因此收敛不依赖这两个字段）、`:58` 新增的 `SuppressesCloudApply`、`:72` 的 `ReusedPendingRecord`；
> 管理页快照 `artifacts/site-snapshot-20261211/remote__index.php:605`（「base 不一致时仍按冲突策略处理」）与
> `:1189`（待审记录带 `base`）。`server/remote-station/upload.php:183` 的 fast-forward 行**本地无副本可核**，
> 该风险按审查结论采信并规避。反证一次实跑（改回旧写法 → 4 项失败，见 E 节该条与上方实测命令）。

> 1.0.0.45 审查轮（第三轮）额外读过：`Features/Remote/{RemoteStateStore,RemoteSyncModule.Upload,RemoteAuditLogger}.cs`、
> `Features/Layout/LayoutModule.cs`（挂接与驱动分支）、`Features/Bridge/CommandAudit.cs`、`Infra/AuditLogCapacity.cs`（新增）、
> `Features/Bell/BellSettings.cs` 的 `MakeupWindowSeconds`（`:225, 525, 671, 711, 747`）、
> `Features/Layout/Controls/CountdownComponentSettings.cs` 与两班 `ComponentLayouts/*.json` 的组件节点实测、
> `.github/workflows/build.yml:77, 115-122`、`tools/verify_release_assets.py:238-244`、`docs/WORKLOG-20261205.md:132`
> （1.0.0.44 归档包哈希）；并做了两次「把修复改回原语义再跑测试」的反证（P2-2 五项、P2-1 一项均按预期失败）。

> 1.0.0.45 第二轮修订额外读过：`Features/Remote/{RemoteLocalSnapshot,RemoteStateStore,RemoteSyncModule,RemoteSyncModule.Upload,RemoteSyncDedup,RemoteStatusText,ConfigDiffBackup}.cs`、
> `Features/Duty/Services/DutyRulesetMonitor.cs`、`Features/Layout/{LayoutModule,LayoutConfig,Controls/CountdownComponent,Controls/CountdownComponentSettings,Controls/RemoteStatusComponent}.cs`、
> `Features/Lucky/{LuckyConfig,LuckyBroadcastService,LuckyPushedIds}.cs`、`Features/Bridge/{HostRestartTarget,CommandDispatcher.Write,CommandDispatcher.Host}.cs`、
> `Features/Bell/{BellSettings,BellTimelineCalculator,BellTimelineService,BellSettingsPage.axaml}.cs`、`Features/Update/PluginUpdateService.cs`、
> `src/ClassExland.Updater/UpdateState.cs`、`ClassExland.sln` 的测试装配。

`src/ClassExland/Plugin.cs:43-50`；`Features/Duty/Controls/DutyComponent.cs:42-53, 137-176`；
`Features/Duty/DutyRegistration.cs:20-43`；`Features/Duty/DutyRulesetState.cs:1-26`；
`Features/Duty/Models/DutySettings.cs:16, 35-45, 229-254`；`Features/Duty/Services/DutyService.cs:82-115`；
`Features/Duty/Reminders/DutyReminderProvider.cs:203, 250`；`Features/Duty/Reminders/DutyReminderText.cs:13`；
`Features/Duty/Popups/DutyPopupCoordinator.cs:56-91`；`Features/Duty/Controls/DutyComponent.axaml:13-34`；
`Features/Bell/BellPrepPolicy.cs:13-77`；`Features/Bell/BellBreakPrepRule.cs:18-28`；
`Features/Bell/BellSettings.cs:535-570, 752`；`Features/Bell/BuiltInBellSounds.cs:11-24`；
`Features/Bell/BellTimelineService.cs:251-338, 403-410, 530`；`Features/Layout/LayoutModule.cs:204-236, 277-292, 390-410`；
`Features/Layout/Controls/CountdownComponent.cs:36-48, 117-160`；`Features/Layout/Controls/RemoteStatusComponent.cs:19-24, 46-58, 143-152`；
`Features/Remote/RemoteStatusText.cs:1-95`；`Features/Remote/RemoteModels.cs:180-222`；
`Features/Remote/RemoteSyncDedup.cs:10-46`；`Features/Update/PluginUpdateRegistration.cs:14`；
`tests/ClassExland.Tests/DutyVisibilityTests.cs:1-19`；`tools/verify_classroom_config.py:295-315`。

配置侧实测对象：`D:\我的文档\教学喵喵包\ClassIsland-19|20\data\Config\ComponentLayouts\{Default,offclass}.json`、
`data\Config\Plugins\yibianhui.classexland\{duty.json,bell-options.json}`。
