# ClassExland 免服务器远程托管研究（2026-11-30）

> 资料检索日期：2026-11-30。本文只做方案研究，未实施、未部署。价格与额度会变化，**需以官方当前页面为准**；合规判断不构成法律意见。

## 1. 结论

首选 **Cloudflare Workers + SQLite Durable Objects（DO）**：用 Worker 兼容现有 HTTP 协议，每台设备一个 DO 原子管理快照、上传、指令和版本。第一阶段可做到客户端零改造；确认/重试、防重放和每设备凭证仍需第二阶段小改造。

Supabase 是次选，适合需要 SQL 管理台、Auth 和审计查询的场景；Firestore + Cloud Functions 也可行。GitHub、ntfy 不应作为控制面。**若学校要求数据存储在中国大陆，以下海外方案均不满足，应另行评估境内合规托管，不能把“亚太提示”当作境内存储。**

远程控制只优化配置，不承担本地铃响；断网、云服务故障或额度耗尽时，教室端必须继续按本地配置工作。

## 2. 现有协议与差距

| 端点 | 当前契约 |
|---|---|
| `GET ManifestPath` | 默认 `/config/manifest.json`，现站可为 `/remote/manifest.php`；支持 `?device=`、`?list=1`；Bearer 鉴权；返回 `head/uploadPath/version/etag/snapshot/commands`，可选响应体 HMAC 头、ETag、`no-store`。 |
| `GET command.php?device=` | Bearer 鉴权；返回带 `id/command/args/apply/dryRun` 的队列及响应体 HMAC。 |
| `POST UploadPath` | 原始 JSON：`base/device/files/core/message`；Bearer + 请求体 HMAC；成功 200，冲突 409 并返回 `head/pending`，错误包含 400/401/413/429/500。 |

兼容层必须保持状态码、字段、大小写 hex 和**原始 JSON 字节**；尤其插件文件内容不能解码重编码，HMAC 必须覆盖最终响应原文。GET 仅网络故障时故障转移，POST 不自动切换，也应保留。

现状缺口：全设备共享令牌；HMAC 未绑定方法、路径/设备参数、时间和 nonce；上传无幂等键；无指令 ACK。`RemoteSyncModule.Upload.cs:377-381` 当前即使指令失败也调用 `MarkCommandApplied`，与“失败下轮重试”注释矛盾，迁移前必须修正。本地脏基线会触发下轮重传，但没有持久 HTTP outbox；指令成功 ID 仅本地保留 200 条，服务端队列不收缩。现版本库每设备保留 20 个提交。

## 3. 方案比较

| 方案 | 端点/客户端改造 | 队列、确认与历史 | 额度、区域与可靠性 | 结论 |
|---|---|---|---|---|
| Workers + DO | 自建协议适配器；首阶段 0 改造 | DO 强一致事务、CAS、幂等、ACK、blob/commit 回滚最贴合 [2] | Free：Workers 10 万请求/日、单次 CPU 10ms；DO 10 万请求/日、读写行 500 万/10 万、存储 5GB [1]。限额用完即报错；辖区仅 EU/US/FedRAMP，APAC 提示不保证且不支持大陆 [3] | 首选 |
| Supabase | Edge Functions 翻译三端点；首阶段 0 改造 | Postgres 事务/RPC 可实现 CAS、队列和版本；Auth/RLS 适合管理端 [7] | Free：500MB 数据库、1GB 文件、5GB 出站、50k MAU、50 万次 Edge Functions；2 项目，闲置一周暂停，无自动备份/PITR、无 SLA [5]。可选东京/首尔/新加坡，无大陆区域 [6] | 次选；Free 不宜作唯一控制面 |
| Firestore + Functions | HTTP Function 适配；无需引入移动 SDK | 文档事务自动重试，适合 head CAS；大快照拆 blob，单文档上限 1MiB [8][9] | Free：1GiB、5 万读/日、2 万写/日、10GiB 出站；备份/PITR 不免费 [8]。亚洲可选香港、台湾、东京、首尔、新加坡等，无大陆 [10] | 可行备选 |
| Appwrite Cloud | REST/Functions 适配；首阶段 0 改造 | Auth、Databases、Functions 可组合 | 达到 Free 限额会冻结；当前具体额度、区域与生产适用性**需以官方当前页面为准** [15] | 需要一体化控制台时再评估 |
| GitHub / ntfy | 不能直接满足三端点；需另建 API，改造大 | Git 可做版本备份；ntfy 是通知缓存，非事务队列/版本库 | GitHub REST 有速率和二级限制 [11]；ntfy 默认开放、topic 近似密码，消息默认内存缓存 12 小时 [12][13] | 不作控制面；仅加密备份或唤醒提示 |

## 4. 推荐概念架构与语义

`教室端 → Worker /remote/* → 设备索引 DO（可选）→ 每设备 DO(SQLite)`；管理端走独立 `/admin/*` + Cloudflare Access/OIDC/MFA。DO 以稳定设备 UUID 寻址，设备名只作显示，避免改名或重名串班。

表：当前快照、SHA-256 blob、commit(parent/tree)、pending、commands(seq/status/attempts/lease/expires)、acks、audit。上传以 `hash(device+base+tree)` 作幂等键，重放返回原结果；`base=head` 才快进，否则进 pending。回滚生成新 commit，不删除历史；DO 的 30 天 PITR 用于灾难恢复，不等于业务版本历史 [2]。定期加密导出到 R2 或独立存储，并实际演练恢复。

指令采用**至少一次投递 + 幂等执行**，不承诺跨“本机副作用与 ACK”的严格一次：新增 `POST /remote/ack.php`，回报成功/失败/未知结果；失败指数退避加抖动，超 TTL 转人工处理。客户端需持久 outbox、修复失败误标记、扩展 ACK；服务端返回 `Retry-After`，过载不猛重试 [4]。高风险命令继续 dry-run/二次确认。

## 5. 认证、隐私与可靠性

保留 HTTPS + Bearer + 原文 HMAC；拒绝 URL token。改为每设备独立凭证，服务端存令牌哈希、加密保存 HMAC 密钥。v2 签名覆盖 `method+path+device+timestamp+nonce+bodyHash`，校验时间窗并缓存 nonce；先双协议并行，再切新客户端。管理密钥放 Secrets，限流、审计脱敏，禁止记录学生内容。

姓名、值日表和课表属个人信息；不满 14 周岁未成年人信息属敏感个人信息。跨境提供还涉及法定条件、告知与单独同意，处理敏感或跨境数据应事前做个人信息保护影响评估 [14]。上线前确认学校授权/监护人同意、最小范围、保留期限、删除导出、DPA/分包商、日志备份区域和泄露预案；默认关闭 core 同步，值日姓名非必要不云端化。DO 的 ID 日志可能落在辖区外 [3]。

按当前 60 秒清单 + 10 秒指令轮询，每设备约 10,080 次/天，2 台约 20,160 次，32 台约 322,560 次；后者会超 Workers/DO 免费日限额，应合并轮询、调间隔或付费。免费层不宜承诺 SLA；监控请求、CPU、SQL 行、存储、失败 ACK 和大陆网络延迟。大 JSON 的 LCS diff 不放在免费 Worker 同步关键路径，改为限量结构 diff 或异步计算。

## 6. 迁移步骤与风险

1. 冻结写入，加密导出 PHP `state/history/config`，校验 tree/head、20 个提交、pending 和命令；不把真实数据提交到 Git。
2. 实现 DO schema、三端点、管理端和 HMAC 兼容测试；旧站改只读，新站成为唯一写入口，禁止双写。
3. 用脱敏设备验证错令牌/错设备/坏签名、409、上传重放、断网 48 小时、失败重试、ACK 丢失、回滚和配额恢复。
4. 先灰度一台，仅开 `bell-options/layout`，关闭 duty/core；观察至少一个完整教学周，再扩设备并保留回滚窗口。
5. 客户端第二阶段上线 outbox、ACK、v2 签名和每设备凭证；验收后按保留策略清理旧站。

主要风险：厂商锁定与跨境合规、免费限额硬停、单设备 DO 过载、时钟偏差导致 v2 拒签、历史容量膨胀、ACK 丢失重复执行、迁移 split-brain。**不推荐** Cloudflare Queues 作权威队列（Free 仅 24 小时保留）、KV 作强一致状态、GitHub Actions 作实时指令通道、公共 ntfy 传学生信息。云不可用时只允许“延迟控制”，不能延误本地铃响。

## 来源

[1] Cloudflare Workers/DO 额度：https://developers.cloudflare.com/workers/platform/pricing/
[2] DO SQLite 事务与 30 天 PITR：https://developers.cloudflare.com/durable-objects/api/sqlite-storage-api/
[3] DO 数据区域：https://developers.cloudflare.com/durable-objects/reference/data-location/
[4] DO 重试与幂等：https://developers.cloudflare.com/durable-objects/best-practices/error-handling/
[5] Supabase 额度：https://supabase.com/pricing
[6] Supabase 区域：https://supabase.com/docs/guides/platform/regions
[7] service_role 绕过 RLS：https://supabase.com/docs/guides/troubleshooting/why-is-my-service-role-key-client-getting-rls-errors-or-not-returning-data-7_1K9z
[8] Firestore 额度：https://firebase.google.com/docs/firestore/quotas
[9] Firestore 事务：https://firebase.google.com/docs/firestore/manage-data/transactions
[10] Firestore 区域：https://firebase.google.com/docs/firestore/locations
[11] GitHub REST 限额：https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api
[12] ntfy 配置与缓存：https://docs.ntfy.sh/config/
[13] ntfy 发布与 topic：https://docs.ntfy.sh/publish/
[14] 《个人信息保护法》：https://www.cac.gov.cn/2021-08/20/c_1631050028355286.htm
[15] Appwrite 当前定价：https://appwrite.io/pricing
