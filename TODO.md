# ClassExland 任务清单

> 与团队任务列表同步；每完成一项在「状态」列打勾，并写明产物路径。
> 状态：⬜ 未开始 / 🔄 进行中 / ✅ 完成（含自检）

| # | 任务 | 状态 | 负责 | 产物 |
|---|---|---|---|---|
| 1 | 确认关键决策并记录 | ✅ | team-lead | `docs/DECISIONS.md`（12 条决策 + 宿主 API 实测结论） |
| 2 | 建立仓库骨架与共享契约 | ✅ | team-lead | `src/ClassExland/Contracts/Contracts.cs`、`Plugin.cs`、`manifest.yml` |
| 3 | BellModule + Harmony 状态覆盖 | ✅ | bell-dev | `Features/Bell/`（10 文件，含 `BellTimelineCalculator` 纯逻辑层） |
| 4 | 值日表核心与组件 | ✅ | duty-dev | `Features/Duty/`（Models/Services/Controls/Views） |
| 5 | 下课值日提醒 + 活动提前 10 分钟 | ✅ | duty-dev | `Features/Duty/Reminders/`、`Activities/` |
| 6 | LayoutModule 界面切换 | ✅ | sys-dev | `Features/Layout/`（含推荐自动化配置生成） |
| 7 | 远程配置同步（快照 + 指令） | ✅ | sys-dev | `Features/Remote/`（HTTPS + Bearer/HMAC + 白名单 + 备份回滚） |
| 8 | 全面运维 CLI | ✅ | cli-dev | `src/ClassExland.Cli/`（`cex.dll` 独立构建 0 错误 0 警告）、`Features/Bridge/` |
| 9 | 旧插件配置迁移 | ✅ | duty-dev | `Features/Duty/Migration/`（RotationCalculator 等 7 文件） |
| 10 | 创意功能（排除 2 项） | ✅ | 各模块分摊 | 见各 `Features/` 目录 |
| 11 | 项目文档 | ✅ | docs-dev | `docs/*.md`（6 篇）、`README.md`、`CONTRIBUTING.md` |
| 12 | CI/CD 与发版 | ✅ | docs-dev | `.github/workflows/build.yml` |
| 13 | 集成构建与验收 | ✅ | team-lead | `docs/ACCEPTANCE.md`、`tests/ClassExland.Tests/`（0 错 / 39 测试全绿） |
| 14 | 推送到 `yiwubianjihui/classexland` | ✅ | team-lead | `main` 111 文件 / 13641 行，origin 已跟踪 |
| 15 | 实机验收（装到 ClassIsland 2.1.0.1 跑 C 节清单） | ✅ | team-lead | `docs/ACCEPTANCE.md` C 节（1.0.0.1，抓到并修复 3 个运行时缺陷） |
| 16 | 打 tag + Release 资产（cipx + SHA256SUMS） | ✅ | team-lead | `v1.0.0.0` → run `44458193363`，资产已发布并核验 SHA256 |
| 17 | 逐节课预备铃提前量（设置页表格 / CLI `--index` / 远程热生效） | ✅ | team-lead | `Features/Bell/BellSlotCatalog.cs`、`BellSettingsPage.axaml`、`Bridge/CommandDispatcher.Bell.cs`、`Remote/RemoteSettingsPage.axaml` |
| 18 | 部署 1.0.0.2 到实机 | ✅ | team-lead | `data/Plugins/yibianhui.classexland/` 已覆盖（DLL MD5 `26F0FD6D…` 与构建产物一致，manifest 1.0.0.2） |
| 19 | 远程控制设置页（面向普通用户） | ⛔ 已移除 | team-lead | 1.0.0.9 起不再注册该页，避免学生误操作；远程配置只由管理员编辑 `remote.json` |
| 20 | 实机打开设置页验收 | ⛔ 作废 | 用户 + team-lead | 页面已移除；改为验证 `cex remote status` 与服务端定向命令下发 |
| 21 | 档案编辑器内嵌预备铃设置 | ✅ | team-lead | `Features/Bell/BellSlotSettingsControl.cs`（`AttachedSettingsTargets.TimePoint`）；`BellSlotSettings` 实现 `IAttachedSettings` |
| 22 | 部署 1.0.0.3 到实机 | ✅ | team-lead | `data/Plugins/yibianhui.classexland/`（DLL MD5 `474B9F2B…` 与构建一致，manifest 1.0.0.3；旧版备份 `artifacts/backup-1.0.0.2/`） |
| 23 | 实机确认档案编辑里能看到「预备铃（ClassExland）」 | 🔄 | 用户 | 启动 ClassIsland → 档案编辑 → 时间表 → 选中上课时段 → 附加设置 |

## 构建收敛记录（Release / net8.0）

| 轮次 | 错误数 | 主要问题 | 处置 |
|---|---|---|---|
| 第 1 轮 | 20 | 命名空间写错（`ClassExland.Shared.Helpers`）、缺 `using`、`ClassPlan` 命名空间 | bell-dev / duty-dev 已修 |
| 第 2 轮 | 14 | Bell 播放签名、Duty 枚举与变量撞名、Bridge 4 类 | 分派 bell/duty/cli/sys |
| 第 3 轮 | 9 | `DutySettingsPage.axaml` 的 `models:` 前缀指向错命名空间 | team-lead 改为 `migration:` |
| 第 4 轮 | 0 | — | 构建成功（9 警告） |

> CI 侧另有一处**非代码**失败：版本校验步骤的中文 `print` 在 Windows runner 上触发
> `UnicodeEncodeError`（cp1252），已由 `PYTHONIOENCODING=utf-8` + `sys.stdout.reconfigure` 修复。

## 已知环境限制

- 本机 bash 工具对中文路径会崩（`0xC0000409`），PowerShell 也无法直接拉起原生进程
  （`CreateProcess` 触发 `AccessViolationException`）。
- **构建统一走 WMI**：`([wmiclass]'Win32_Process').Create('"C:\Program Files\dotnet\dotnet.exe" build <sln> ... -flp:logfile=<log>')`，
  再单独读 `build.log`。日志是 GBK，读出来中文会乱码，但行号与错误码可用。

## 工作纪律

- 每次提交/阶段结束追加 `docs/PROGRESS.md`，写清做了什么、验证了什么、下一步是什么。
- 不确定项先问用户，再写 `docs/DECISIONS.md`，不自行假设。
- 不碰个人敏感名单文件；不上传任何真实学生数据。
- **只有 RemoteSync 模块可以写配置文件**，其余模块一律通过它落盘。

---

## 2026-11-30 本轮任务（分支 `dev/20261130-layout-remote-settings`）

> 完整需求、已确认信息、外部脚本修复核验和待确认项见 `docs/HANDOVER-20261130.md`。

| # | 任务 | 状态 | 负责 | 产物 |
|---|---|---|---|---|
| 35 | 只读梳理需求、代码、分支与不确定项 | ✅ | team-lead + 3 个只读智能体 | `docs/HANDOVER-20261130.md` |
| 36 | 建立开发分支与持久化接续文档 | ✅ | team-lead | 本地分支、本文件、接续文档 |
| 37 | 修复连续无课间状态判断与上下课轮询 | ✅ | layout-dev | Bell/Layout 修复 + 307 项测试 |
| 38 | 核对预备铃、11:57/17:10/22:17、字号 +0.05 | ✅ | layout-dev | 19/20 源包 + `tools/verify_classroom_config.py` |
| 39 | 融合部署日志与上课提示备份 | ✅ | docs-dev | `release/1.0.0.21` 与本地 main 证据提交 |
| 40 | 补齐无设置界面功能设置并修复无效选项 | ✅ | settings-dev | 统一设置页、Lucky/Duty/Remote 设置 |
| 41 | 改造远程控制页、配置文件入口与分组 | ✅ | remote-dev | 版本/状态/同步/上传/历史/回滚入口 |
| 42 | 远程看板、命令发送与低频 Windows 通知 | ✅ | remote-dev | loopback 看板 + Toast 冷却 |
| 43 | 调研免自有服务器远程托管方案 | ✅ | research-dev | `docs/REMOTE-HOSTING-RESEARCH-20261130.md` |
| 44 | 增加预备铃前提前切换界面计时 | ✅ | layout-dev | `PrepareLayoutSwitchLeadSeconds=60` |
| 45 | 构建、测试、文档与推送前确认 | ✅ | team-lead | 307 测试全绿；服务端与配置快照已验证；开发分支已推送 |

### 无人值守决策清单

- [x] 部署证据融入 `main + release/1.0.0.21`，不改写旧 tag。
- [x] 只提交脱敏证据、哈希和索引；原始师生提示备份不入库。
- [x] 只允许 push 普通开发分支；tag/Release/插件二进制发布禁止。
- [x] 11:57、17:10、22:17、上课界面调整同时应用于 19+20。
- [x] 上课界面调整为 `ClassScale 0.7→0.75`。
- [x] 轮询默认 1 秒；预备铃前提前切界面默认 60 秒。
- [x] 远程看板仅本机 loopback，命令沿用白名单，禁止任意 shell。
- [x] 同步成功且版本变化时通知，最短间隔 10 分钟，不含姓名。
- [x] 允许本地校验后推送配置快照；插件二进制仍不发布。
- [x] D 盘不足时，新增长期构建/临时产物转 F 盘。

---

## 2026-12-01 双通道插件发布与远程自动更新

> 分支：`feat/remote-plugin-update-20261201`。目标：插件市场发布 + 现有服务器远程自动更新。

| # | 任务 | 状态 | 负责 | 产物 |
|---|---|---|---|---|
| 46 | 核查 ClassIsland 更新 API 与市场格式 | ✅ | research-team | 官方文档 + 程序集证据 |
| 47 | 建立分支与更新协议设计 | ✅ | team-lead | 本文件 + `docs/DESIGN-REMOTE-PLUGIN-UPDATE-20261201.md` |
| 48 | 服务端版本清单与下载端点 | ✅ | server-dev | `server/remote-station/update.php` + `update-channel.example.json` |
| 49 | 客户端签名更新器 | ✅ | updater-dev | `src/ClassExland.Updater/`（等待退出/改名切换/失败回滚/重启） |
| 50 | 远程命令、状态与通知 | ✅ | remote-dev | `plugin.check` / `plugin.update` / `plugin.status` |
| 51 | 插件市场发布 | 🔄 | release-dev | `plugin-index.yml` 已按官方字段修正；tag/Release/PR **待用户确认** |
| 52 | 测试、构建与文档收尾 | ✅ | team-lead | 373 单测全绿；Python 工具测试通过；PHP lint 待部署时执行 |
| 53 | 自动更新档位：默认自动应用并重启，设置页可关 | ✅ | team-lead | `PluginUpdateService.AutoCheckOnceAsync`/`TryAutoApplyAsync`、`UpdateOptions`（`update-options.json`） |
| 54 | 设置页与看板拆成「检查 / 下载暂存 / 应用并重启」 | ✅ | team-lead | `RemoteSettingsPage`、`LoopbackWebPage`、`LoopbackCommandCatalog` |
| 55 | Release 正文补插件市场 MD5 块 | ✅ | docs-dev | `.github/workflows/build.yml` + `tools/verify_release_assets.py` |
| 56 | 服务端部署与发布 | ⬜ | 用户确认后执行 | 见 `docs/HANDOVER-20261201.md` 第 4 节清单 |
| 57 | 连堂课功能（衔接不放学/不切界面/不弹值日/短提示） | ✅ | team-lead | `Features/ClassFlow/`、`tools/verify_classroom_config.py` |
| 58 | 晚辅导分段提示（做题/讲课） | ✅ | team-lead | 同上（`class-flow.json` 已下发 19/20） |
| 59 | 全部通知去掉全屏蓝色遮罩 | ✅ | team-lead | Bell / Duty 活动提醒 / Lucky 广播统一 Empty mask |
| 60 | 桌面「换课 · 上课提示」快捷方式进部署脚本 | ✅ | team-lead | `ensure-shortcut.ps1` + `deploy.template.bat` 5.5 步 |
| 61 | 删除两班「（旧）」死布局、清 10:15 课间名、活动提前 10 分钟 | ✅ | team-lead | 19/20 源包 + `_config-backups/20261201-flow` |
| 62 | 设置菜单改回多个独立入口 | ✅ | team-lead | `Plugin.cs` 注册 5 页，删除聚合页 |
| 63 | 两班上课提示按备份区分 | ✅ | team-lead | `tools/apply_tips_backup.py`、`tools/tips_workbench/` |

### 安全默认值

- [x] 更新包必须校验 SHA256 与 HMAC，拒绝路径穿越和错误插件 ID。
- [x] 替换前备份当前插件，失败自动回滚。
- [x] **默认自动应用并重启，但设置页可关**：后台每 6 小时检查，发现新版本下载校验暂存后，在课间/放学窗口自动替换并重启；`AutoApply` 默认开，关掉则只暂存等人工点「应用并重启」。
- [x] 远程立即更新必须显式确认（`restart=now` + `confirm=yes`）。
- [x] 插件市场路线只发布经过验证的 `1.0.0.22`，不复用已发布 tag。
- [x] 本轮不执行任何对外动作：不 push `main`、不打 tag、不发 Release、不部署服务端、不提 PluginIndex PR。
