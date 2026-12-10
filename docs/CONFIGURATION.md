# 配置说明

本文件说明 ClassExland 的全部配置项、默认值与示例 JSON。

## 配置文件位置与编辑方式

- 配置文件位于 ClassIsland 提供给插件的配置目录（由 `PluginConfigFolder` 提供，通常在 ClassIsland 数据目录下的 `Config/Plugins/yibianhui.classexland/`）。
- 首次启动会自动创建下列文件；目录内还会生成 `Backups/`（备份）、`Cache/`（缓存）和审计日志 `audit.log`。
- **推荐通过插件设置页或 CLI 修改配置**。直接编辑 JSON 时请先完全退出 ClassIsland：CLI 检测到 ClassIsland 正在运行会拒绝离线写入；写入采用"备份 → schema 校验 → 临时文件 + 原子替换"。
- 任何时候都可用 `cex config doctor` 校验时间表、自动化与插件配置的一致性。

| 文件 | 用途 |
|---|---|
| `bell.json` | 每节课的预备铃提前量（根为数组，CLI 直接读写） |
| `bell-options.json` | 预备铃全局选项（默认提前量、下课延迟、预告、铃声、Harmony 开关） |
| `duty.json` | 值日表、组件显示、提醒与 TTS |
| `activities.json` | 特殊活动（根数组） |
| `activity-options.json` | 活动提前提醒的全局选项（提前开关与分钟数） |
| `layout.json` | 上课/下课界面切换 |
| `remote.json` | 远程同步（默认关闭） |
| `bridge.json` | 本机指令桥与令牌位置 |
| `classisland-snapshot.json` | 远程同步使用的宿主配置快照 |

> 字段命名以运行时配置文件为准；以下示例基于 v1.0.0.0 的设计与共享契约。

---

## 1. `bell.json` + `bell-options.json` — 预备铃与课堂状态

配置拆成两个文件，避免 CLI 读写每节课时被全局选项污染：

- **`bell.json`**：根为 **JSON 数组**，一项对应一节课，真值字段是 `prepSeconds`。`cex bell list/set` 直接读写它。
- **`bell-options.json`**：全局参数（对象），字段名 PascalCase。

每节课的提前量最终会写入课表 `TimeLayouts[i].Layouts[i].AttachedObjects[我方GUID]`（跟随档案与课表，不影响其他档案）；`bell.json` 是兜底副本，档案读取失败时仍可用。**档案里的值优先于 bell.json**，所以 CLI / 远程改完必须同步档案——本插件已自动处理（见下）。

三个入口写的是同一份数据，改哪个都一样：

| 入口 | 适合 |
|---|---|
| ClassIsland「档案编辑 → 时间表」选中上课时段 → 附加设置「预备铃（ClassExland）」 | 一边看课表一边改，最直观 |
| 插件设置页「预备铃 → 每节课提前量」表格 | 批量改多节 |
| `cex bell set --index N --prep 90` 或远程指令 `bell.set` | 脚本 / 远程 |

在附加设置里关掉这一项，等同于"这一节没单独配置"，会回退到 `bell.json` 或默认值。

> **预备铃按节启用，默认不响。** 每节课要在档案的附加设置里打开开关（并填提前量）才会响；
> 新建的节次默认是关闭的。`bell.json` 里每节的 `enabled` 也默认 `false`。
>
> **只有上课时段（`TimeType = 0`）会响预备铃。** 课间（`TimeType = 1`）等非上课时段的附加设置不参与时间轴计算，
> 现在也不再为它们显示可编辑的开关（历史残留的课间条目已清理）。
>
> **下课之前不响预备铃。** 预备铃只在该节前面确实是课间（真的下过课）时生成；
> 连续上课段（如 07:00–07:05 与 07:05–07:25 连排、20:00 与 20:40 连排）之间不会插入预备铃，
> 这类节次只保留「正式上课」与「下课」两个提醒。
>
> 显式关闭的节次用 `NoPrep(-1)` 表示"这一节不响"，不是回退到默认 120 秒。

**预备铃模式（1.0.0.17 新增）**：每节可选 `Fixed / ByBreak / Off` 三种，档案编辑器的「预备铃（ClassExland）」
附加设置里有下拉；单节设置优先于全局 `DefaultPrepMode`：

| 模式 | 含义 |
|---|---|
| `Fixed` | 固定提前量（`prepSeconds` 秒），旧行为 |
| `ByBreak` | 按前一节课间时长自动算：**10 分钟课间→提前 2 分钟、15 分钟→提前 3 分钟、不足 10 分钟或无课间→不响**；规则表在 `bell-options.json` 的 `BreakPrepRules` 可调 |
| `Off` | 无预备铃：不响铃、不发预告；但这节课到点仍会把界面切到上课状态（正式上课由宿主原生提示） |

无预备铃的节次照样生成「正式上课」事件用于切换界面状态，只是插件不再弹「现在正式上课」窗口。

### bell.json（每节课）

```jsonc
[
  {
    "id": "<slotKey>",        // 稳定键：档案ID|开始HH:mm:ss|结束HH:mm:ss
    "prepSeconds": 120,       // 该节提前量（0–600 秒）
    "enabled": true,
    "slot": "周一课表 · 第 3 节 09:40-10:20",  // 可读标签，仅用于展示
    "subject": "数学",         // 可选
    "prepMode": "ByBreak"      // 可选：Fixed | ByBreak | Off；缺省跟随全局
  }
]
```

数组里没有的节次使用 `defaultPrepSeconds` 与全局 `DefaultPrepMode`。

### bell-options.json（全局）

```jsonc
{
  "EnableBell": true,
  "DefaultPrepSeconds": 120,          // 默认提前量（秒）
  "ClassEndDelaySeconds": 120,        // 下课延迟 D（秒），0–300
  "PreNoticeLeadSeconds": 60,         // 预告提醒：预备铃前 N 秒（原"上课前 60 秒提醒"平移到此处）
  "PreNoticeOverflow": 0,             // 0=裁剪到课间中点 | 1=跳过预告 | 2=保持原时间
  "MakeupWindowSeconds": 1800,        // 已停用：启动补发窗口（秒）。补发逻辑 FireMakeup/FindMakeup 自 1.0.0.22 起移除，字段仅为兼容旧配置保留
  "EnableHostStateOverride": true,    // Harmony 全局覆盖：预备铃时进入 PrepareOnClass，正式上课进入 OnClass
  "EnableBellSound": true,
  "BellSoundPath": "sounds/prep-bell.wav", // 相对路径按插件配置目录；空表示不播放
  "BellVolume": 0.8,                  // 0.0–1.0
  "PreNoticeSoundEnabled": true,      // 预备铃前 60 秒的独立提示音
  "PreNoticeSoundPath": "sounds/pre-notice.mp3",
  "PreNoticeVolume": 0.8,
  "KeepAwake": true,                  // 运行时阻止系统空闲睡眠（允许熄屏）
  "DefaultPrepMode": "ByBreak",       // Fixed | ByBreak | Off（默认 Fixed；班级包用 ByBreak）
  "BreakPrepRules": [                 // ByBreak 模式规则：课间≥N分钟 → 提前M秒
    { "breakMinutes": 10, "prepSeconds": 120 },
    { "breakMinutes": 15, "prepSeconds": 180 }
  ],

  // ---- 普适化：无预备铃例外可自定义（1.0.0.31）----
  "NoPrepBreakNames": ["午休", "间操"], // 名称包含这些词的课间之后不设预备铃
  "NoPrepBreakWindows": [],            // 例如 ["14:15-14:30"]；精确匹配课间起止
  "LunchBreakMinutes": 60,             // 课间达到该分钟数视为午休
  "LongBreakToleranceMinutes": 5,      // 规则阈值之外还能容忍的分钟数
  "EnableClassPrepare": true,          // 没有预备铃的课提前静默切界面
  "ClassPrepareLeadSeconds": 60        // 静默提前秒数
}
```

> 说明：`PreNoticeSound*` 是「预备铃前 60 秒」的独立提示音，不等于预备铃本身；
> `BellSoundPath` 才是 10/15 分钟规则下的预备铃。两者可分别开关。

> **已停用字段（保留但不再生效，勿删）**：
> - `MakeupWindowSeconds`——1.0.0.22 起启动补发逻辑（`FireMakeup` / `FindMakeup`）已移除，代码里再无调用点；设置页该项已置灰并标注「已停用」。删除字段会让旧配置读出默认值，故仅保留。
> - 倒计时组件设置里的 `ShowAfterSchool`——1.0.0.40 起 `CountdownComponentPolicy.ShouldShow` 恒为 `true`（`Features/Layout/Controls/CountdownComponent.cs:152-156`），渲染分支不再读该值；组件设置页同样置灰标注。位置 `Features/Layout/Controls/CountdownComponentSettings.cs:21-34`。

### 逐节课调整的三条路径（效果一致）

1. **设置页**：ClassIsland 设置 → ClassExland 预备铃 → 「每节课提前量」，勾选「单独设置」并填秒数，点「应用每节课设置」。
2. **CLI**：`cex bell list` 查序号 → `cex bell set --index 3 --prep 90 --yes`（写后立即热生效）。
3. **远程**：清单 `commands` 里下发 `{"command":"bell.set","args":{"index":"3","prep":"90"},"apply":true}`，
   或在 `snapshot.pluginConfigs` 里给 `bell.json` 整份数组（同步完成后自动重载并同步档案）。

> 宿主自带的上课前/上课提醒通过"一键配置"写入档案的宿主 GUID 附加对象并可直接回滚，不体现在这两个文件中。

时间线行为（`T` 为正式上课时刻，`N` 为该节提前量，`D` 为下课延迟）：

| 时点 | 事件 | 行为 |
|---|---|---|
| `T − N − 60s` | 预告提醒 | 纯提醒，不改状态 |
| `T − N` | 预备铃 | 响铃 + 遮罩；进入 `PrepareOnClass`，布局按上课处理，倒计时到正式上课 |
| `T` | 正式上课 | 仅一行文字提醒，不再切换状态 |
| `T_end + D` | 下课 | 触发值日展示；若期间又进入上课则取消 |

边界：`N + 60s` 大于前一课间时按 `preNoticeOverflow` 取中点或跳过；连续两节课以下一节的预备铃优先，自动取消上一节待触发的下课；无课/休息日/临时调课按当天实际生效的 `ClassPlan` 计算。

---

## 2. `duty.json` — 值日表与提醒

轮换计算在**根级** `rotation`（字段 `startDate` / `periodDays` / `mode` / `skipWeekdays`），当前批次由根级 `activePlanIndex` 指定；`skipWeekdays` 用 `0=周日 … 6=周六`，跳过日不消耗"第 N 天"计数（对齐 DutyList 语义）。

> ⚠️ **字段大小写是混合的**：带 `[JsonPropertyName]` 的字段用 camelCase（`enabled` / `plans` / `rotation` /
> `startDate` / `periodDays` / `mode` / `skipWeekdays` / `activePlanIndex`），其余字段用 **PascalCase**
> （`WeekDays` / `TimeSlots` / `Items` / `Project` / `Persons` / `SlotLabel` / `Weekday` / `Scope` /
> `ClassEndDelaySeconds` …）。宿主用 `ConfigureFileHelper` 的默认序列化选项，不做大小写归一。
>
> 手工编辑、脚本迁移或远程快照都要照这个规则写：把 `WeekDays` 写成 `weekDays`，插件会静默读不到、
> 退回默认值（周一至周五），而且不会报错。判断依据：插件自己保存的 `duty.json` 就是这个混合形态。

> 🕗 **时段名不写具体时间**：界面、主界面徽章、提醒文案都只说「上午 / 下午 / 傍晚 / 晚上」，
> 单个覆盖整天（跨度 ≥ 6 小时）的时段说「全天」。如果旧配置里把开始时间当标签（`07:00`），
> 插件加载时会自动换成粗粒度名字，并把 `Items` 里对应的 `SlotLabel` 一起改掉——
> 时段边界仍然按 `Start` / `End` 判断，换的只是显示用的名字。

```jsonc
{
  "enabled": true,
  "activePlanIndex": 0,              // 当前启用的 plans 下标
  "rotation": {
    "startDate": "2026-09-01",
    "periodDays": 7,
    "mode": "Week",                  // Day | Week | Month | Manual
    "skipWeekdays": []               // 0=周日 … 6=周六
  },
  "plans": [
    {
      "Name": "值日表",
      "Enabled": true,
      "Scope": "FullDay",            // Morning | Afternoon | FullDay | Custom
      "WeekDays": [true, true, true, true, true, false, false], // 周一…周日
      "TimeSlots": [
        // Label 是粗粒度说法（上午 / 下午 / 傍晚 / 晚上 / 全天），不要把 07:30 这种时间当名字
        { "Label": "早读", "Start": "07:30:00", "End": "08:00:00" }
      ],
      "Items": [
        {
          "Project": "扫地",
          "Persons": "张三,李四",    // 分隔文本（非数组）
          "Color": null,
          "RemindEnabled": true,     // 是否在提醒中显示该项目
          "SlotLabel": "早读",       // 必须与某个 TimeSlot 的 Label 一致
          "Weekday": -1              // -1=每天；0=周日 … 6=周六
        }
      ]
    }
  ],
  "classEndDelaySeconds": 120,       // 下课延迟 D（0–300）；期间进入上课自动取消本次下课
  "maskDurationSeconds": 5,          // 特殊活动宿主遮罩时长
  "overlayDurationSeconds": 15,      // 值日弹窗/活动正文显示时长；值日弹窗到时自动关闭
  "enableClassEndReminder": true,
  "enableTtsSpeech": false,          // TTS 人名朗读，默认关（走宿主已装语音引擎）
  "reminderTitle": "值日提醒",
  "reminderTemplate": "{items}",
  "showSlotBadge": true,             // 主界面组件显示时段徽标
  "enableChecklist": false,          // 值日完成勾选 / 交接记录
  "checks": [],
  "enableHolidaySkip": false,        // 节假日跳过（本地校历，离线可用）
  "holidays": [],
  "enableLuckyPicker": false,        // LuckyPicker 联动随机抽值日生
  "luckyPickerNamesFile": ""         // 本地名单文件；禁止上传公网
}
```

主界面组件严格单行（`[时段徽标] 项目：张三、李四 · 项目：王五`），超长省略，字体继承宿主 `MainWindowBodyFontSize`，编辑模式强制可见。**没有值日人员时整块隐藏**（1.0.0.43 起：时段存在但所有人员为空/空白也算无人；1.0.0.44 起下课布局还用 `yibianhui.duty.hasPerson` 反向规则把整行收起），组件层不再输出「暂无安排」占位；「暂无安排」只保留在下课弹窗/提醒的兜底文案里。实现位置 `Features/Duty/Controls/DutyComponent.cs:155-176`、`Features/Duty/Models/DutySettings.cs:246-248`；全局规则集状态由 `Features/Duty/Services/DutyRulesetMonitor.cs`（单例宿主服务）维护，不再依赖组件实例存活。所有数据仅保存在本地。

下课后值日使用独立弹窗：物理下课 + `ClassEndDelaySeconds` 到达后只弹一次，热重载不会重放；弹窗显示人名优先、项目次要、提醒模板正文，支持自动关闭、点击窗外关闭、拖动移动。进入上课或出现特殊活动提醒时关闭旧值日弹窗。不再提供大扫除/整屏模式。

---

## 3. `activities.json` / `activity-options.json` — 特殊活动

`activities.json` 的 CLI 契约是**根数组**，每项是一条活动；早期对象格式 `{ "activities": [...] }` 仍可读取但写出时统一为数组。提前提醒的全局选项（`EnableAdvanceNotice` 默认 `true`、`AdvanceMinutes` 默认 `10`）存放在独立的 `activity-options.json`（见决策记录 #5）。

每条活动的契约字段为 `id` / `name` / `enabled` / `rotationMode` / `reminderTimes`，其中 `reminderTimes` 是 TimeSpan 序列化得到的字符串数组（形如 `"16:25:00"`）。输入兼容 `HH:mm`（如 `"16:25"`）与 `HH:mm:ss` 两种写法，写出时统一规范化为 `HH:mm:ss`。

`activities.json`：

```jsonc
[
  {
    "id": "trial-homework",
    "name": "试写作业",
    "enabled": true,
    "rotationMode": "Week",          // Month | Week | CustomStart
    "reminderTimes": [ "16:25:00", "17:05:00" ], // TimeSpan -> HH:mm:ss 字符串
    "CustomStartDate": "2026-09-01",
    "ActiveGroupIndex": 0,
    "Groups": [                      // ActivityGroup：按 Monday…Sunday 存名单分隔文本
      {
        "Name": "第1组",
        "Monday": "张三,李四",
        "Tuesday": "王五,赵六",
        "Wednesday": "",
        "Thursday": "",
        "Friday": "",
        "Saturday": "",
        "Sunday": ""
      }
    ],
    "MessageTemplate": "{names}",
    "WeekConfirmed": false,          // 周确认：未确认的周不弹活动提醒
    "ConfirmedWeekKey": "",
    "IncludeDutyNames": true,        // 提醒附带当前值日名单
    "SchoolDaysOnly": true           // 仅上学日提醒
  }
]
```

`activity-options.json`：

```jsonc
{
  "EnableAdvanceNotice": true,
  "AdvanceMinutes": 10               // 活动开始前 N 分钟提醒并附带值日名单
}
```

> `Persons` 与名单文本的分隔符支持 `、`、`，`、`,`、`;`、`；`、`/`、空格、全角空格、换行与制表符；导出 CSV 时人员逐行拆开。活动触发走 BellModule 时间轴，不单独起定时器，与值日表共用提醒通道与组件渲染器。内置"试写作业"预设可从旧插件一键导入。

---

## 4. `layout.json` — 界面切换

布局名可配置，默认沿用你现有的 `Default` / `offclass`。本插件**不直接覆写** `Automations/Default.json`；若 SDK 未提供触发注册扩展，可通过“生成推荐自动化片段”按钮把片段粘贴进现有动作集。

自动选择优先级：**手动目标 → 指定星期时间规则 → 当前稳定锚点 → 上课/下课兜底**。稳定锚点格式为 `class:<TimeLayoutId>|slot:<原始序号>` 或 `break:<TimeLayoutId>|slot:<原始序号>`。

```jsonc
{
  "Enabled": true,
  "ClassComponentConfig": "Default",   // PrepareOnClass / OnClass
  "ClassScale": 0.7,
  "ClassOpacity": 0.5,
  "BreakComponentConfig": "offclass",  // Breaking / AfterSchool
  "BreakScale": 1.0,
  "BreakOpacity": 0.7,
  "ClassEndDelaySeconds": 120,        // 仅用于生成宿主自动化片段；插件实际下课延迟由 bell-options.json 控制
  "Targets": {
    "晚间食": {
      "ComponentConfig": "Default",
      "Scale": 0.7,
      "Opacity": 0.5,
      "Anchors": ["break:b44c5ca5-3232-4559-ba64-6adfda4dcd5e|slot:20"]
    }
  },
  "TimeRules": [
    {
      "Name": "晚间食",
      "Enabled": true,
      "Target": "晚间食",               // class / break / Targets 中的命名目标
      "StartTime": "17:05:00",
      "EndTime": "17:45:00",           // 不包含结束时间
      "DaysOfWeek": [1, 2, 3, 4, 5]    // 0=周日，1=周一…6=周六
    }
  ]
}
```

时间规则由宿主每秒 tick 检查，到开始时间切换，到结束时间恢复当前课表锚点或上课/下课兜底；最多保留 32 条。多条规则同时命中时按 `StartTime`、`Name` 排序取第一条。设置页“界面切换”中可直接编辑时间规则 JSON 并保存热重载。

> 插件实际下课延迟由 `bell-options.json` 的 `ClassEndDelaySeconds` 统一计算，`ClassEnd` 事件本身已在物理下课后 D 秒触发；`LayoutModule` 收到后立即按当前时间规则、稳定锚点或状态兜底应用下课布局，不读取宿主 `CurrentState`、不做周期对账，也不二次延迟。值日弹窗使用同一个 `ClassEnd` 事件。`layout.json` 的同名字段仅用于可选宿主自动化片段。

---

## 5. `remote.json` — 远程同步（可选，默认关闭）

地址不写进代码；只在这里（或环境变量）配置你自己托管的服务器。详见 [REMOTE-SYNC.md](REMOTE-SYNC.md)。

```jsonc
{
  "Enabled": false,
  "ServerUrl": "",                   // 规范域名，必须 https；用于证书与 Host，换服务器时保留
  "ActiveServerUrl": "",              // 当前优先连接地址，可填 IP；留空则使用 ServerUrl
  "BackupServerUrls": [],             // 其他备用地址，按顺序尝试；同样只允许 https://
  "ManifestPath": "/remote/manifest.php",
  "UploadPath": "/remote/upload.php",// 留空时按清单路径推导（manifest.php → upload.php）
  "DeviceName": "初一2班",            // 同一服务器按名字区分设备；留空时仅单设备可用
  "BearerToken": "",                 // 管理员给的令牌；不写进代码
  "HmacSecret": "",                  // 可选；配了就对响应原文与上传请求体双向签名
  "FetchTimeoutSeconds": 15,
  "PollIntervalSeconds": 60,         // 周期轮询：先查服务端新版本，再查本地变更并上传
  "CommandPollSeconds": 10,          // 指令单独轮询（最短 5 秒），服务端点「立即下发」后很快生效
  "AutoUpload": true,                // 本地四个配置有变化时自动上传
  "EnableSnapshotSync": true,        // 是否应用服务端下发的插件配置快照
  "EnableCoreConfigSync": false,     // 高风险：课程表 Settings.json / Profiles
  "EnableCommandQueue": true,        // 是否执行服务端下发的指令
  "Loopback": { "Enabled": false, "Port": 18765, "Token": "" }
}
```

字段名大小写按实际 JSON 原样写；`remote.json` 由插件自己的 `RemoteConfigStore` 读写，
不受值日表那套混合大小写规则影响。连接顺序为 `ActiveServerUrl` → `ServerUrl` → `BackupServerUrls`；
`ActiveServerUrl` 可填 IP，证书仍按 `ServerUrl` 的规范域名校验，IP 请求携带该域名 Host。
`BackupServerUrls` 最多保留 8 个合法 HTTPS 地址；只读请求在解析/连接失败或超时后依次尝试，HTTP 错误码不切换。
POST 上传只使用当前首选地址，不自动切换，避免主站已接收但响应丢失时重复提交。
上次应用的版本、服务端 head 与本地文件指纹记在 `remote-state.json`（自动生成，别手改）。

---

## 6. `bridge.json` — 本机指令桥

CLI 与远程指令队列共用同一命令层。令牌在插件首次启动时生成到本机用户目录（仅当前用户可读），不落网、不进仓库。

```jsonc
{
  "Enabled": true,
  "AllowLoopbackOnly": true,         // 只接受本机 IPC 命名管道；不开 HTTP 端口
  "AllowedCommands": [               // 允许通过指令桥执行的命令白名单
    "status", "bell.list", "bell.set", "duty.show", "duty.import",
    "duty.rotate", "activity.test", "layout.switch", "config.doctor",
    "backup", "restore"
  ],
  "TokenPath": "bridge.token",       // 相对配置目录；实际文件权限仅当前用户可读
  "AuditLogPath": "audit.log"        // 写操作审计日志
}
```
## 7. `lucky.json` — LuckyPicker 联动（可选，默认关闭）

把 LuckyPicker 抽到的名字广播到 ClassIsland。LuckyPicker 是独立程序、无 IPC，
这里只读监听它的历史文件，详见 [LUCKY-PICKER.md](LUCKY-PICKER.md)。

```jsonc
{
  "Enabled": false,                  // 总开关；默认关，打开后才读文件
  "HistoryPath": "",                 // 留空 = %LOCALAPPDATA%\LuckyPicker\history.json
  "PollIntervalSeconds": 2,          // 轮询间隔（1–600 秒）
  "MaskDurationSeconds": 5,          // 顶部遮罩时长
  "OverlayDurationSeconds": 12,      // 正文时长
  "MessageTemplate": "本次抽到：{names}",
  "MaskTitle": "幸运摇人",
  "EnableSpeech": false,             // 是否朗读（走宿主语音引擎）
  "SkipExistingOnStart": true        // 开机只播新抽选，不刷历史
}
```

没有任何设置页：改文件即可，下一轮轮询自动生效。命令行见 `cex lucky status` / `cex lucky announce`。
