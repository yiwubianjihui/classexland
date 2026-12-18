# 同步状态持续失败 / "多个操作正在进行" 原因裁定（2026-12-16）

> 触发：教室验收反馈——同步状态始终显示失败；设置页出现**英文**提示，大意
> "有多个实例/操作正在进行，请先完成最先的那个"；用户明确这是在**「远程控制」设置界面**看到的，
> 从 19 班掉线起一直如此，20 班随后同样。
> 性质：**代码级分析 + 服务器侧只读取证**，未取得教室机 audit.log 原文，按证据强度分级给结论。

## 〇、关键澄清：那句英文提示不属于 ClassExland

- ClassExland 的设置页标题是**「远程同步」**，全部文案为中文；全项目 grep 无任何
  "instance / in progress / another / first / complete" 用户可见文案（`RemoteSettingsPage.axaml`、所有 .cs）。
- 因此用户看到的英文提示 +「远程控制」界面 = **宿主 ClassIsland 自带的远程控制/集控功能**，
  与 ClassExland 插件的「远程同步」是**两个不同的东西**。
- 含义：这条提示本身与 ClassExland 的配置同步状态无直接关系；但它和"19 班掉线"同时出现，
  提示宿主远程控制通道在教室机上可能处于异常/多连接状态。

## 一、服务器侧证据（强证据，已核实）

| 设备 | last_seen | 云端快照版本 | 待执行指令 |
|---|---|---|---|
| 志成十九 | 2026-12-14 19:44:15（约 40 小时未更新） | `20261212-130426-a153` | 0 |
| 二十天骄 | 2026-12-16 12:12:31 | `20261206-030153-eaa9` | 0 |

- 心跳由 `server/remote-station/command.php:178-179` 的**指令轮询**刷新：`cx_touch_last_seen`，
  最多 60 秒一次。**19 班心跳停在 12-14，等于指令轮询从那时起就没再成功打到服务器。**
- 指令队列为 0 ⇒ 不是"某条指令卡住反复失败"拖垮状态；是更上层的轮询/网络通道问题。

## 二、结论（按可能性排序）

### 结论 A（最可能）：教室机升级到了 1.1.0.0，但本机配置/网络使其与新版服务端契约不匹配，或升级后插件未真正加载新代码

理由：
1. 19 班掉线时间点（12-14 19:44）与 1.1.0.0 候选包在教室部署的时间吻合；
   20 班随后同样 ⇒ 是"升到新版本后"的共同现象，不是单机偶发。
2. 服务器 `update.php` 在 12-16 本轮才部署兼容修订版；而 19 班 12-14 掉线前的
   `last_seen` 说明问题发生在**服务端改动之前**，根因不在本轮 update.php 改动。
3. 两个班云端快照版本都很旧（12-06 / 12-12），说明**自升级后配置同步与指令轮询都没成功过**——
   不是"同步偶尔失败"，而是插件远程模块整体没在工作。

### 结论 B（代码级确证的隐患，会在升级后触发并放大症状）：`_syncGate` 自锁

调用链（1.1.0.0 仍存在）：

```
SyncTickAsync / SyncNowAsync 持 _syncGate
  └─ SyncOnceAsync (RemoteSyncModule.cs:498)
       └─ ExecuteCommandsAsync (行 806，仅 EnableCommandQueue)
            └─ dispatcher.ExecuteAsync(remote.sync)
                 └─ WriteRemoteSyncAsync (CommandDispatcher.Write.cs:351)
                      └─ SyncNowAsync() → 再次 WaitAsync(_syncGate, 90s)  ← 自锁
```

- `_syncGate = SemaphoreSlim(1,1)` 不可重入（RemoteSyncModule.cs:39）。
- 若云端清单 `manifest.Commands` 里带一条 `remote.sync`（管理页"立即同步"按钮生成，
  `server/remote-station/index.php:1045`），应用该清单时会自锁 90 秒，
  报"上一次同步仍未结束"，并把状态写成失败。
- 这与用户看到的"有操作正在进行，请先完成最先的那个"语义一致。

**但**：当前两班指令队列为 0，且自锁只会造成 90 秒失败、不会让心跳停止 40 小时，
所以它**不是掉线的主因**，是叠加症状。

### 结论 C（对"提示原文"的判断）

我方远程/桥接代码里没有任何含 "instance / 实例 / 正在进行 / 请先完成" 的用户可见文案
（全仓 grep 已确认）。这句提示**不是 ClassExland 自己生成的**，最可能来自：
- 宿主 ClassIsland 的插件管理页（多插件实例/重复加载提示），或
- 本机控制看板里"更新检查"卡片（LoopbackWebPage.cs:327-330 显示"更新失败/更新中"），
  用户按大意转述。

## 三、建议的下一步（按优先级）

1. **拿教室机第一手日志**（决定性证据）：
   `D:\ClassIsland-19\data\Plugins\yibianhui.classexland\audit.log` 最后 100 行，
   以及插件目录 `manifest.yml` 的 version、DLL 摘要，确认是否真为 1.1.0.0、失败在哪个 stage。
2. **核对教室机到服务器的连通**：从教室机 `curl` / 浏览器访问
   `https://classisland.yibianhui.cn/remote/manifest.php?device=志成十九` 与
   `command.php`，看是否被代理/证书/防火墙拦（本机 curl 有 TLS 握手问题，教室机需单独确认）。
3. **修复代码隐患 B**：`SyncOnceAsync` 执行指令时用独立 token/跳过 `remote.sync` 自调用，
   或把 `ExecuteCommandsAsync` 移出 `_syncGate` 持有区；补一条自锁回归测试。
4. 若教室机仍是旧 DLL（1.0.0.44/45），则优先排查升级包是否真正落盘、宿主是否重启加载。

## 四、排除项

- 本轮部署的 `update.php` 兼容修订版不是根因：19 班掉线早于该改动约 40 小时。
- 线上 `update-channel.php` / cipx 摘要已核验无误，与本次故障无关。
- 本机 `D:/ClassIsland-19` 是 1.0.0.32 / 12-03 旧测试副本，不是教室机当前状态，不作证据。

## 六、★ 最终裁定（12-17 00:40，取得教室机 H:/audit.log 后，**推翻上文猜想**）

> **2026-12-17 01:10 修正**：本节日志事实成立，但两条根因推断（"command.php 端点单独不通"与
> "38486536 幽灵待审"）已被第七节的实测与服务器对账推翻，以第七节为准。

取得教室机真实 `audit.log`（1736 行，12-12 09:42 → 12-16 17:35）后，根因确定如下。
**上文第五节的"DLL 没升级 / 网络被拦"两个猜测均被日志推翻，以下为准。**

### 证据（日志原文）

- 事件统计：`command-poll-fail` 643、`poll` 444（成功）、`command-poll-exception` 321、
  `poll-fail` 159、`poll-exception` 152、`apply-skip-pending` 5、`upload-pending` 2。
- **网络错误原文**：`所有远程服务器地址均无法连接：https://classisland.yibianhui.cn: 请求超时`，
  自 12-14 18:05 起密集出现，直到 12-16 17:35；12-12 还有大量 HTTP 500（当时 state.php 权限问题，已修）。
- **但 poll 并未全停**：12-16 17:31:39、17:32:40、17:33:41、17:34:42 连续四次 `[OK] remote poll :: 已是最新版本 20261212-130426-a153`。
  同一时段 `command-poll-exception` 却在超时 ⇒ **poll 通、command 不通**，二者端点不同（manifest.php vs command.php）。
- **待审记录**：12-16 17:30:26 `[OK] remote apply-skip-pending :: pending=38486536`（短哈希=本机内容指纹）。
- **服务器真实状态**（只读取证）：志成十九 version `20261212-130426-a153`、`updated_at 2026-12-14 08:00:46`、
  commands=0、history pending 12 条（最新 `b2b505fa…` 12-14 16:23）；二十天骄 version `20261206-030153-eaa9`、pending 1 条。
- **`38486536` 不在服务器任何 pending 记录里** ⇒ 它是本机单方面记下的内容指纹，服务器没有对应待审。

### 根因（两条，互相独立）

**根因 1 —— command.php 端点不通是同步状态显示失败/心跳停的直接原因。**
日志里 `poll` 成功但 `command-poll` 持续超时，服务器 `last_seen` 停在 12-14 19:44（心跳由 command.php 刷新）。
说明教室机到 `/remote/command.php` 的请求被拦/超时，而 `/remote/manifest.php`（poll）多数时候能通。
这是**网络/端点层面**问题，不是插件逻辑，也不是 DLL 版本问题（日志证明 12-14 08:01 还成功 applied 了新版本）。

**根因 2 —— "待审"是本机幽灵待审 + 抑制逻辑的 stalemate。**
`SyncOnceAsync`（`RemoteSyncModule.cs:519`）用 `SuppressesCloudApply(pendingHash, contentHash, pendingVersion, serverVersion)`
判定：本机 pending 指纹 == 当前内容指纹 且 pendingVersion == 服务器版本 → 抑制云端覆盖，记 `apply-skip-pending`，
状态显示"待审"。此刻本机 pending=`38486536`、服务器版本停在 `20261212-130426-a153` 未变，
而服务器 history 里根本没有 `38486536` 这条 pending ⇒ **本机记着一条服务器上不存在的待审**，
且因服务器版本不再推进，抑制条件恒成立 → 状态永远停在"待审"，除非：
① 本机内容变化（重新上传），② 服务器发布新版本，③ 手动强推清掉 pending。

### 与用户描述的对应

- "同步状态始终显示失败" = 根因 1（command.php 超时 + poll-exception 写入失败状态）。
- "又显示待审" = 根因 2（幽灵 pending 抑制，12-16 17:30 重新出现）。
- 英文提示"多个实例/操作在进行" = 宿主远程控制界面，与 ClassExland 无关（见第〇节）。

### 处置建议（按优先级）

1. **修 command.php 超时（根因 1）**：从教室机实测 `https://classisland.yibianhui.cn/remote/command.php?device=志成十九`
   与 `manifest.php` 的连通，对比 DNS/TLS/CDN；本机 curl 有 TLS 失败先例。服务器侧两端点现均 200，问题在教室机到端点的路径或 CF 节点。
2. **清幽灵待审（根因 2）**：三选一——
   a) 管理页把志成十九的 12 条 pending 处理掉（发布或丢弃），并确认二十天骄那 1 条旧 pending；
   b) 教室机上做一次**手动上传（force）**，用新内容指纹覆盖 pending 记录，打破 stalemate；
   c) 直接编辑教室机 `remote-state.json` 清掉 `PendingUpload*` 字段（需先备份，风险高，最后手段）。
3. **代码改进**：`SuppressesCloudApply` 应引入 pendingId 与服务器 history 的对账，或对
   "pendingVersion 长时间未变"设超时兜底，避免幽灵待审永久抑制；`poll` 与 `command-poll` 的超时/状态应分开上报，别让 command 失败污染同步状态。

### 已排除（日志证明）

- DLL 未升级：12-14 08:01 `remote applied :: version=20261212-130426-a153` 成功应用过。
- 本轮 update.php / update-channel 改动是根因：网络错误早在 12-14 18:05 就出现，早于本轮部署。
- `_syncGate` 自锁：日志无任何 90 秒超时/自锁证据，降为潜在风险，非本次根因。

## 五、最终裁定（12:40 补充"英文提示 / 远程控制界面"信息后，已被第六节取代）

1. **那句英文提示来自宿主 ClassIsland 的「远程控制」，不是 ClassExland**。ClassExland 设置页叫
   「远程同步」且全中文，代码里没有这句英文。因此不要把这条提示当作插件同步失败的根因——
   它反映的是宿主集控通道状态，与插件配置同步是两件事。
2. **真正需要解释的是两班心跳/同步停摆**：19 班指令轮询自 12-14 起没成功打到服务器（心跳停 40h），
   20 班随后同样。时间线与"12-14 升级 1.1.0.0"吻合，且早于本轮服务端 update.php 改动。
3. **优先怀疑**：① 升级时两班插件 DLL 未真正加载到 1.1.0.0；或 ② 教室机到
   `classisland.yibianhui.cn` 的 HTTPS 被拦（本机已有 TLS 握手失败先例）。两者都会让远程同步整体停摆。
4. **自锁隐患 B 仍要修**，但它只造成阶段性失败，不能解释 40 小时掉线，作为独立 bug 处理。
5. **决定性证据**：教室机 audit.log 末 100 行 + 插件 manifest 版本 + 教室机到服务器连通性。
   拿到即可在"DLL 没升级"与"网络被拦"之间定论。

## 七、★★ 复核校正与处置（2026-12-17 01:10，**取代第六节的根因结论**）

第六节的日志统计（事件计数、时间线、`apply-skip-pending pending=38486536`）全部成立，
但两条根因推断经服务器实测与 `history` 待审队列对账后不成立。修正如下。

### 1. 根因 1 修正：不是 `command.php` 端点单独故障，是**整条 Cloudflare 代理链路不稳**

| 测试路径 | 结果（2026-12-17 00:56–01:05 实测） |
|---|---|
| 服务器本机 `https://127.0.0.1` + Host 回环 | manifest 17–23 ms、command 18–21 ms（均 401 无令牌，等价耗时） |
| 本机直连源站 `154.201.66.241` + Host 头 | 带令牌 200：command 0.26–0.29 s、manifest 0.4–1.1 s（另一轮 0.69–2.83 s / 1.37–2.9 s） |
| 本机经 Cloudflare 域名 | TLS 握手 0.58–2.40 s、TTFB 1.12–3.62 s；随后 12/12 次 TLS 请求以 `SSL: UNEXPECTED_EOF` 失败（2.5–8.4 s） |

- 两个端点源站侧几乎同样快（~20 ms），根本不存在「poll 端点通、command 端点不通」的端点差异。
- 客户端**每个请求都 `new RemoteHttpClient(cfg)`**（新 `HttpClientHandler` → 新 DNS/TCP/TLS 握手），
  且 `CommandPollSeconds=10` 是 `PollIntervalSeconds=60` 的 6 倍频率；经 CF 时单次握手就常 >1 s 且会断流，
  15 s 超时的 `HttpClient` 自然先在 command 轮询上大量超时，poll 每 60 s 偶有侥幸成功。
  12-16 17:31–17:34 四次 poll OK 与同刻 command 超时正是这个形态，不是端点差异。
- `last_seen` 同时由 `manifest.php:115`（每次成功 poll）与 `command.php:179`（指令轮询）刷新；
  停在 12-14 19:44:15 正好对应日志 19:44:16 最后一条 `poll OK`，**不能**作为「command 心跳单独断了」的证据。
- 12-12 的 159+643 次 HTTP 500 是当日 `state.php` 权限故障，已修，与本次无关。

### 2. 根因 2 修正：**不是幽灵待审**，`38486536` 是合法待审候选 `b2b505fa…` 的内容指纹

- 代码链路：`RemoteSyncModule.Upload.cs:410` `MarkPendingUpload(contentHash, result.Version, pendingId)`；
  `RemoteSyncModule.cs:525` 日志打印的是 `pendingHash`（内容指纹）前 8 位，**不是** `pendingId`。
- 日志：12-14 16:23:55 `upload-pending :: 自动上传：layout.json 修改 pending=b2b505fa…`；
  此后到 12-16 17:30 无任何 upload / upload-reuse / applied 记录 ⇒ `PendingUploadHash` 保持 16:23 写入的值，
  即 `38486536…`。
- 服务器 `api.php?resource=history&device=志成十九`（直连，带令牌）实测待审队列 **12 条**，
  最新一条 `id=b2b505fa1700237278c9dd4559eea91dd71b69ab323990fd117b0f9ce8e31055`、
  `createdAt=2026-12-14T16:23:55+08:00`、`changedFiles=["layout.json"]`，与 16:23:55 日志的 pendingId 完全对应；
  `currentVersion=20261212-130426-a153` 未变。二十天骄待审 1 条（11-28）。
- `SuppressesCloudApply` 三个条件（pendingHash==当前内容指纹、pendingVersion==serverVersion）同时成立
  正是设计预期：本机内容 = 已上传待审候选，服务端未变 ⇒ 不拿旧快照覆盖，界面显示「待审」。
  **「待审」不消失是因为 12 条 pending 一直没在管理页处理（采用或丢弃），不是本机幻觉。**

### 3. 本轮已落地的修复

- **网络路径（立即生效，无需发版）**：让教室机绕开 Cloudflare。
  - 方案 A（推荐，一次覆盖同步 + 插件更新 + 管理页）：Cloudflare 把 `classisland` 记录改为 **DNS only（灰云）**；
    源站证书是 `*.yibianhui.cn`，直连可用。
  - **已执行（2026-12-17 07:01）**：Cloudflare zone `yibianhui.cn`（`69ec2284…`）记录
    `classisland.yibianhui.cn A 154.201.66.241`（id `5fb01e24…`）的 `proxied` 由 `true` 改为 `false`（仅 DNS，灰云），
    其余记录未动。07:02 复核：`223.5.5.5` / `1.1.1.1` DoH 均返回 `154.201.66.241`（TTL 300）；
    经域名带令牌请求 `manifest.php` / `command.php` 均 200（0.7–3.7 s，非 CF 路径）；
    服务器设备列表 `last_seen` 立即从 12-14 / 12-16 跳到 **07:01:39（志成十九）/ 07:01:43（二十天骄）**
    ——两班教室机在改完 DNS 后 30 秒内自动恢复轮询。U 盘 `ActiveServerUrl` 脚本不再需要执行（留作备用）。
  - 方案 B（不动 CF，仅改教室机 `remote.json`）：加 `"ActiveServerUrl": "https://154.201.66.241"`。
    客户端已支持「先试 IP + `Host: classisland.yibianhui.cn`，证书按主域名校验，失败回退原域名」；
    脚本与说明已放 `artifacts/direct-fix-20261217/`，并复制到 U 盘 `H:/ClassExland-直连修复-20261217/`。
    `RemoteConfigStore.Load()` 每轮轮询都重读该文件，保存后 ≤60 s 生效，无需重启宿主。
- **客户端代码（已改、已测，未发版/未改版本号）**：
  - `RemoteHttpClient`：超时从 `HttpClient.Timeout` 改为每次请求 `CreateLinkedTokenSource + CancelAfter`
    （`.cipx` 仍 ≥120 s），使同一客户端可发送多次请求；否则复用后第二次改 `Timeout` 会抛异常。
  - `RunCommandLoopAsync`：整个指令轮询循环复用同一个 `RemoteHttpClient`（keep-alive），
    仅在 `RemoteEndpoints.ConnectionKey(cfg)`（地址/代理/超时）变化时重建并释放旧的，
    消除每 10 秒一次 DNS+TCP+TLS 握手；`PollCommandsOnceAsync` 增加可选共享客户端参数。
  - `RemoteEndpoints.ConnectionKey` + 单测 `ConnectionKey_地址代理超时任一变化都需重建客户端`。
  - 验证：`dotnet build ClassExland.sln -c Release` 0 错；`dotnet test -ClassExland.sln -c Release --no-build` **638/638** 通过。
- **运维待办（需人工）**：管理页处理志成十九 12 条待审（重点最新的 `b2b505fa`，即 12-14 16:23 的 `layout.json` 改动；
  发布或丢弃）与二十天骄 1 条旧 pending；不处理则修好网络后状态仍会显示「待审」。

### 4. 遗留边界（未改，后续可选）

- 若管理员在服务器**丢弃**最新 pending 且不发布新版本，客户端 `PendingUploadId`/`PendingUploadHash` 只在本机、
  manifest 不回传服务端待审状态，本机会继续显示「待审」，且 `RemoteUploadDedup.Decide` 的 `AlreadyPending`
  会跳过自动上传，直到本机内容变化或手动强传。改进方向：manifest 带设备最新 `pendingId`，
  本机对账不一致即清 pending；或 pending 记录加超时兜底。
- 若日后源站 IP 变更，方案 B 的 `ActiveServerUrl` 需同步改；方案 A（DNS only）无此问题。

### 5. 待审清理结果（2026-12-18 00:44 执行）

- 执行前复核：志成十九 14 条（新增 00:38 `b9bdfad7`、00:41 `78aedeed` 两条为用户测试改动，确认丢弃）、二十天骄 1 条。
- 管理页动作：**采用** 志成十九 `b2b505fa…`（12-14 16:23 的 layout.json：`晚间食` 目标组件配置 `Default → dinnerbreak`），
  服务器发布新版本 **`20261218-004419-5cc9`**（commit `2c4f4b8e…`，仅 `layout.json`，旧版本可回滚）；
  其余 **14 条全部丢弃**（19 班 13 条 + 20 班 1 条）。两班待审队列均为 0。
- 生效确认：00:45:52 志成十九心跳推进、版本列已显示 `20261218-004419-5cc9`，未产生新待审；二十天骄仍 `20261206-030153-eaa9`（下次开机轮询即正常）。

### 6. 2026-12-18 12:25 复查：待审复发 = 空 diff 待审（语义未变但字节被改写）

- 12-18 07:41:14 志成十九上传 `b25537f9…`「同步后上传本机差异」（base=00:44 新 head），管理页显示 **0 个文件变更**。
  它由 `SyncOnceAsync` 应用 00:44 版本后 `differs` 判定「本机与远端不同」触发；上传内容与线上快照
  经 JSON 解析/重排后完全一致，只有原始字节差异（空白、`\u` 转义、键顺序等），
  服务端 `cx_diff_lines` 规范化后 diff 为空 ⇒ 人工发布模式仍建了 pending ⇒ 客户端 UI 再次「待审」。
- 根本缺陷两处：
  1. 服务端 `upload.php` review 模式对「语义等于当前已发布快照」的上传仍入待审队列（不比对发布树，也不比对语义）；
  2. 客户端 `SyncOnceAsync` 的 `differs` 用原始字符串比较，宿主/插件重写同一 JSON 的格式即误判为本机改动。
- 12:25:29 已将 `b25537f9…` 采用发布为 `20261218-122529-e51d`（内容与前一版语义一致，仅收编本机字节形态），
  教室机下一轮成功轮询后即为最新版本且不会再生空待审（服务端快照字节与教室机一致）。
- 代码修复（本地仓库，未部署）：`RemoteLocalSnapshot.SemanticallyEqual`（JSON 语义比较）+ `differs` 改用语义比较；
  `upload.php` 对语义相等的上传直接返回 `200 {unchanged:true}` 不入待审；客户端 200 处理识别 `unchanged`（记 `upload-noop`、不弹通知）。
  `dotnet test` 639/639 通过，`php -l` 无语法错误。
- 截至 12:28，志成十九最后一次**真实**心跳为 11:57:45（12:21 的 last_seen 是诊断请求刷新，勿当真）；
  若长时间不再刷新，说明教室侧轮询仍被网络问题间歇打断，需调大超时/放缓指令轮询（已备脚本
  `artifacts/tune-poll-20261218/`）或等带长连接复用的新版插件。
