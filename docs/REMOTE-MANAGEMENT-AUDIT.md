# 远程管理能力盘点（2026-12-03）

> 目标：同时管理多个班级，不必每次到教室。本文盘点既有能力、本次部署与缺口，
> 作为下一轮远程运维功能的依据。服务端源码在 `server/remote-station/`。

## 1. 已具备

### 配置
- 每设备独立快照（7 个插件配置 + 可选核心配置），blob/tree/commit 内容寻址。
- 客户端上传、服务端 `review` 待审、管理页「发布 / 丢弃」、逐文件 diff。
- 版本历史、回滚到任意提交、设备克隆（`device_clone`）。
- 管理页可直接编辑并发布某个设备的配置（`publish`，逐文件、白名单 + JSON 校验）。
- 客户端三方合并（1.0.0.30+）：本地未变才应用远端；冲突保留本地并归档。

### 指令
- 每设备指令队列，客户端每 10 秒轮询；执行后 `ack` 删除。
-（1.0.0.34）ack 同时带 `results`（ok/message/脱敏 data），管理页显示执行结果与重试次数；
  新增 `app.restart`、`remote.reload`，支持定时/过期指令。
- **广播到所有设备**：管理页目标设备选「所有设备（`*`）」。
- `apply` / 预览两种模式；命令名来自共享命令层（bell / duty / activity / layout /
  config / remote / plugin / backup / audit / web / class / lucky）。
- 双向 HMAC：请求与响应都能签名。

### 设备与安全
- 设备新增 / 改名 / 克隆 / 删除 / 切换；列表显示版本、文件数、指令数、
  `last_seen`、`last_ip`。
- 管理页密码 + CSRF；配置上传 Bearer + HMAC；文件名白名单；禁止键过滤；
  发布前备份；失败回滚。
- 服务端 `index.php` 单页管理：设备、配置、待审、指令、版本历史、策略、安全。

### 客户端
- 自动轮询 / 自动上传 / 云端优先 / 冲突保护 / 空基线待审。
- `LockUi` 设置页只读；同步完成 Windows 通知（60 秒合并）；`KeepAwake` 防休眠。
- 自建更新通道（`update.php` + `update-channel.php` + cipx）与 GitHub Release 双通道。

## 2. 本次部署（2026-12-03）

- 1.0.0.34 服务端已通过 FTP 覆盖 `lib.php / command.php / index.php`，
  更新通道指向 1.0.0.34（size 609461，SHA256 `eea36c33…`）；GitHub Release
  同版本资产已发布（CI 哈希 `4a8c367f…`）。管理页与更新端点均已冒烟。

- FTP（`DSHroot`）部署了 `update.php / upload.php / index.php / lib.php` 与
  `data/update-channel.php`、`downloads/classexland/1.0.0.32/ClassExland.cipx`。
- 服务端进入 **review 模式**（默认）：上传返回 202 + 待审，管理页发布才 bump 版本。
- `update.php` 已验证：latest 1.0.0.32，size 606121，SHA256 `411569c0…`。
- **指令定时与过期**（新）：
  - `command_add` 支持 `not_before`（datetime-local，服务器时间）与
    `expires_minutes`（默认 1440，0=永久）。
  - `command.php` 只下发「已到执行时间且未过期」的指令；过期指令自动清理。
  - 管理页队列表格显示计划时间；已用探针设备端到端验证：
    未到期时 `commands: []`，到期后出现，随后删除探针。

## 3. 缺口（按多班管理价值排序）

### P0（1.0.0.33 已完成 ✅）
1. **指令结果回传**：客户端 ack 携带 `results`；服务端写 `attempts` / `last_result`，
   保留最近 20 条 `command_results`；管理页显示结果与重试次数。
2. **远程重启 / 重载**：`app.restart`（高危，`confirm=yes`）与 `remote.reload`
   （重载预备铃、布局与宿主核心设置）已加入共享命令层。
3. **批量发布**：管理页支持「以当前设备为模板 → 勾选多台 → 预览逐设备差异 →
   按 `file:path` 保留差异键 → 确认发布」。
4. **在线/离线告警**：指令轮询兼作心跳（60 秒节流）；超过 10 分钟无心跳在设备列表
   标红并在页顶告警。

### P1
5. 设备分组/标签（19/20/实验班），批量选择与按组广播。
6. 分设备令牌/权限：现在所有设备共用一个 token，泄露影响全部。
7. 更新分批（cohort）与按设备灰度；回滚通道已在 `update.php` 预留。
8. 配置模板 + 设备覆盖层：一份基础配置 + 每班差异（提示音、值日开关等）。
9. 管理页操作审计视图（现在只有 `audit.log` 文件）与导出。

### P2
10. 远程截图 / 实时状态（需要宿主提供界面截图或状态 API）。
11. 远程锁定（仅看板 / 禁止本地操作）。

## 4. 下一轮

1. 设备分组/标签、按组广播与批量选择。
2. 分设备令牌/权限，降低单 token 泄露影响面。
3. 更新分批（cohort）与按设备灰度。
4. 配置模板 + 设备覆盖层（批量发布已提供基础能力）。
5. 管理页操作审计视图与导出。

P0 的实施细节见 [REMOTE-P0-20261203.md](REMOTE-P0-20261203.md)。

## 5. 访问入口提醒

- 域名当前关闭解析；管理页需用 `classisland.yibianhui.cn` 的 Host 才能命中站点。
  在管理机加一行 hosts 即可：`47.238.193.61 classisland.yibianhui.cn`。
- 客户端 `remote.json` 的 `ActiveServerUrl` 已是 IP，`ServerUrl` 保留域名作后备。
- 服务端 FTP：`ftp://47.238.193.61:21`（根目录为 `/www/wwwroot`，被动模式需用公网 IP）。
