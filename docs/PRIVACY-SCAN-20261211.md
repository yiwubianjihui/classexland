# 公开仓库凭据 / 隐私扫描（2026-12-11，1.0.0.45 提交门禁）

> 仓库 `yiwubianjihui/classexland` 是**公开仓库**，因此每次提交前都要跑一遍全仓库扫描。
> 本轮扫描对象 = `git ls-files -co --exclude-standard` 的 330 个文本文件（二进制/资源 14 个跳过）。
> 扫描脚本：`artifacts/scan_repo_20261211.py`（在 gitignore 的 `artifacts/` 下，不入仓库；
> 规则与判定口径写在本文件里，需要复用时照抄规则即可）。

## 1. 规则

| 规则 | 判据 | 本轮结果 |
| --- | --- | --- |
| `credential-literal` | `token|secret|password|passwd|pwd|api_key|access_key|private_key|hmac_secret` = 引号字面量（≥8 字符），带占位符白名单 | 11 处命中，**全部是单测夹具**（`test-bearer-token`、`audit-hmac-secret`、`test-update-secret`、`hmac-secret` 等），逐条人工核对为合成值 |
| `github-token` / `aws-key` / `private-key-block` / `jwt` / `slack` / `basic-auth-header` | 已知凭据形态 | 0 命中 |
| `url-with-credentials` | `scheme://user:pass@host` | 0 命中 |
| `cn-mobile` / `cn-id-card` | 手机号 / 身份证形态 | 0 命中 |
| `roster-name` | **以两班权威副本 `duty.json` 的 40 个真实人名为基准**，在仓库文本里逐名匹配（人名不打印、只报位置） | 修复前 3 行命中，**修复后 0 命中**（见第 3 节） |
| `possible-name-list` | 名单语境行内的顿号中文列表启发式 | 22 处命中，逐条抽查均为普通中文短语（如「课前、课后、档案」），误报 |
| IP 提及 | IPv4 字面量（排除 `1.0.0.x` 版本串、`0.` / `255.` / `127.` ） | 见第 2 节，本轮未新增 |

## 2. IP 与服务器信息

- 真实出现过的公网 IP：`47.238.193.61`（旧机）、`154.201.66.241`（新机），
  均在 **HEAD 已有的** `docs/HANDOVER-*.md`、`docs/REMOTE-MANAGEMENT-AUDIT.md`、`docs/TODO-20261202-*.md`、
  `tests/ClassExland.Tests/RemoteEndpointTests.cs` 里，属用户既定选择（内存记录：主站已迁新机、客户端主用 IP）。
- 其余为 `127.0.0.1`（桥接只监听回环）、`192.0.2.10`（TEST-NET-1 文档地址）、
  `47.1.1.1`（更新协议单测的假地址）、`2.0.0.x` / `2.1.0.1` / `9.0.0.0`（版本号不是 IP）。
- **本轮新增文件没有写出任何公网 IP**：`docs/SITE-SNAPSHOT-20261211.md` 只写域名并显式说明
  「该 IP 已存在于既有文档，本次未新增暴露面」。
- 源码侧复核：`src/` 内域名 / IP / 凭据字面量 **0 命中**，服务器地址与令牌只来自 `remote.json`（用户机器本地）。

## 3. 已脱敏的既存师生姓名（本次改动）

扫描在 3 个**已跟踪**文件的既有记录里发现真实学生姓名（19 班值日/抽选历史摘录）：

| 位置（脱敏前） | 形态 |
| --- | --- |
| `CHANGELOG.md:519`（1.0.0.45 改动后行号） | 通知日志摘录 `抽到了：<真实姓名>` |
| `docs/PROGRESS.md:527` | 同上 |
| `docs/HANDOVER-20261128.md:319` | 值日组配置示例 `Monday:"<4 个真实姓名>"` |

- 核对结论：三处在 `git show HEAD:<文件>` 里**就已存在**，本次提交**不新增**任何 PII
  （脚本按「工作区命中 − HEAD 命中」逐文件比对，结果为「本次改动新增 PII 的文件：无」）。
- 处理方式：本提交把这三行的真实姓名替换为 `某同学`，并在行尾加注
  `〔2026-12-11 脱敏：原记录含真实学生姓名，已替换为占位符；git 历史与两班权威配置副本仍需按用户决定处置〕`。
  沿用 `tools/sanitize_deploy_evidence.py` 的「原值不入库、只留可追溯标记」思路。
- **未做、需要用户定调**：git 历史里的姓名仍在（`main` 与 `feat` 的既有提交已公开）。
  彻底清除需要 `filter-repo` 重写历史 + 强推，属破坏性/发布操作，**本次未执行、也未请求授权**。
  可选替代：把这三份历史文档从仓库移除（新提交删除，历史仍可检出）——同样要用户决定。

## 4. 目录级门禁

- `artifacts/`（含 `artifacts/site-snapshot-20261211/` 服务器源码快照、拉取与扫描脚本、本轮扫描脚本）
  由 `.gitignore:22` 排除，本轮 `git status --porcelain --ignored` 复核为 `!! artifacts/`，未进入索引。
- `docs/deploy-evidence/` 只保留 `*.sanitized.*` 与 `SHA256SUMS.txt` / `evidence-index.*`，
  无 bcrypt 哈希、无 `review_token` / `hmac_secret` 实值（按第 1 节凭据规则复扫 0 命中）。
- 未纳入索引的本机路径：两班权威配置副本 `D:\我的文档\教学喵喵包\…`（只读校验，未复制进仓库）。

## 5. 门禁结论

- 凭据：**NO_HARDCODED_CREDENTIALS**（11 处字面量均为单测合成值，形态规则 0 命中）。
- 隐私：工作区**NO_PERSONAL_INFO**（真实人名 0 命中）；既存 PII 已在本提交中脱敏，
  **git 历史残留为未闭环项**，已上报等待用户决定是否重写历史。
- 本轮提交仅在本地 `feat/remote-plugin-update-20261201`，**未 push、未打 tag、未发布**。

## 6. 审查轮复扫（2026-12-11 深夜，P2-1/P2-2/P2-3 + 仓库卫生 + 两条建议）

同一脚本（`artifacts/scan_repo_20261211.py`，名单基准仍从两班 `duty.json` 运行时读取，值不打印）复跑：

- 扫描范围：`git ls-files -co --exclude-standard` = **337** 个文本文件（二进制/资源 14 个跳过）。
  相比上一轮多出的 6 个新文件全部是本轮代码/测试：
  `src/ClassExland/Infra/AuditLogCapacity.cs`、`tests/ClassExland.Tests/{RemoteUploadReuseConvergence,RemoteStateNullCollections,LayoutReconcileDriver,DeprecatedSettingCompat,AuditLogCapacity}Tests.cs`。
- **`roster-name` 规则 0 命中**（40 个真实人名逐名匹配，本轮改动未新增任何师生姓名）。
- `credential-literal` 命中仍全部落在**既有**单测夹具的合成值（`test-bearer-token` / `audit-hmac-secret` /
  `test-update-secret` 等），本轮 6 个新文件 0 命中——逐文件 grep `token|secret|password|hmac|https?://|IPv4`
  只有一处中文注释里的「1.0.0.45」被版本串误捕，没有任何凭据字面量、URL 或 IP。
- 公网 IP：**0 新增**。本轮改动文件的 IP 命中只有 `2.0.0.0` / `2.1.0.1` / `2.0.0.2` 这类版本号误判；
  `47.238.193.61`、`154.201.66.241` 只出现在 HEAD 已有的 `docs/HANDOVER-*` 等历史文档里，位置未变。
  面板入口、FTP/SSH 凭据 0 命中。
- 新增文档内容核对：`docs/ACCEPTANCE.md` 的「打包非确定性」块只写哈希值与 CI 文件行号，
  `docs/CONTRIBUTING.md` 只写构建命令，均不含主机名、路径以外的敏感信息。
- 目录级门禁复核（`git status --porcelain --ignored`）：`!! .trae/`、`!! artifacts/`、`!! TestResults/`、
  `!! src/ClassExland/cipx/`、各项目 `bin/`、`obj/` 均被排除，索引内 `.trae` 条目 **0**
  （`git ls-files | grep -c '^\.trae'` = 0，历史上也从未提交过）。
- **仓库卫生（必修 5）落地**：`.gitignore` 新增整目录忽略 `.trae/`（`:26`，提交 `e38afbb`，相对 `f12a163` 是
  **+4 行**：1 空行 + 2 行注释 + 1 行规则，`35fd950..a075cd5`），`git check-ignore -v .trae/mcp.json`
  → `.gitignore:26:.trae/`。该文件含本机绝对路径与 MCP 注册信息，本轮起连同同类文件一起挡在索引外。
  - 订正（第二轮审查 P3-3）：本条目原先写成「由只忽略 `.trae/mcp.json` 改为整目录忽略」，**不成立**。
    实际核对：`git show f12a163:.gitignore` 里 **没有任何 `trae` 规则**（末尾只有 `data/`、`artifacts/`）；
    `git log --all -S'trae' -- .gitignore` 只有 `e38afbb` 一条，`git log --all -S'.trae/mcp.json' -- .gitignore`
    **0 条**——「只忽略单个文件」的规则从未进入任何提交，所以本轮不是「放宽」而是**首次入库**。
    `.trae/mcp.json` 本身也从未被跟踪（`git log --all --diff-filter=A -- .trae` 为空，`git ls-files | grep -c '^\.trae'` = 0），
    它此前只是本机工作区里一个未被忽略、也未被提交的文件。门禁结论不变（索引内仍 0 条 `.trae`）。
- 本轮工作区改动清单与交付内容完全一致（**12 改 + 6 新 = 18 个文件**，`git diff --name-status f12a163..f17cfa7`
  与 `git diff --stat` 的 `18 files changed, 1143 insertions(+), 37 deletions(-)` 对得上；
  无第三方文件、无临时产物混入）。
  - 订正（第二轮审查 P3-3）：原写「10 改 + 6 新」是漏计，实际修改文件为 12 个——
    `.gitignore`、`CHANGELOG.md`、`docs/{ACCEPTANCE,CONTRIBUTING,PRIVACY-SCAN-20261211}.md`、
    `src/ClassExland/Features/{Bridge/CommandAudit,Layout/LayoutModule,Remote/RemoteAuditLogger,Remote/RemoteStateStore,Remote/RemoteSyncDedup,Remote/RemoteSyncModule.Upload}.cs`、
    `tests/ClassExland.Tests/ConfigStoreCacheTests.cs`。

## 7. 第 3 轮复扫（2026-12-11 深夜，审查 P2-1 收敛口径修正 + P3-2/P3-3 文档订正）

同一脚本（`artifacts/scan_repo_20261211.py`，名单基准仍从两班 `duty.json` 运行时读取，人名不打印）复跑：

- 本轮改动 8 个文件：`src/ClassExland/Features/Remote/{RemoteStateStore,RemoteSyncDedup,RemoteSyncModule,RemoteSyncModule.Upload}.cs`、
  `tests/ClassExland.Tests/RemoteUploadReuseConvergenceTests.cs`，文档 3 个（本节、`docs/ACCEPTANCE.md`、`CHANGELOG.md`）。
  **没有新增文件**，所以扫描规模仍是 337 个文本文件。
- **`roster-name` 0 命中**（40 个真实人名逐名匹配）；`possible-name-list` 启发式本轮 **23 处**（§1 记的 22 处是当时的工作区，
  计数随文档增补浮动，判定口径不变），逐条抽查均为普通中文短语（如 `docs/HANDOVER-20261211.md:143` 的
  「午休、间操、眼保健操」），没有一处是人名。落在本轮改动文件里的只有 `CHANGELOG.md:766` 与
  `docs/PRIVACY-SCAN-20261211.md:17` 两条**既有行**的既有误报，位置未变。
- `credential-literal`：本轮改动文件 **0 命中**。全仓库 35 处「需人工判定」命中 = 11 处 `credential-literal`
  （单测夹具合成值 `test-bearer-token` / `audit-hmac-secret` / `test-update-secret` 等 9 处 + `tools/test_update_endpoint.py:20-21`）
  + 23 处 `possible-name-list` + 1 处 `url-with-credentials`，全部落在既有文件的既有位置——其中
  `docs/PRIVACY-SCAN-20261211.md:14` 那条是**规则说明本身**（表格里写着 `scheme://user:pass@host`，被自己的形态规则捕获），
  在 `git show f17cfa7` 的同行同形，属既有误报。已知凭据形态（GitHub token / AWS / 私钥块 /
  JWT / Slack / Basic-Auth 头）、手机号、身份证：本轮同样 0 命中。
- URL / 公网 IP：本轮改动文件 **0 新增**，没有写出任何 `https?://` 或主机地址。脚本的「IP 提及」信息行里
  `src/ClassExland/Features/Remote/RemoteSyncModule.cs → 2.1.0.1` 是宿主版本号（`git show f17cfa7` 同文件已存在该行），
  `2.0.0.x` / `9.0.0.0` 同理是版本串；`47.238.193.61`、`154.201.66.241` 只在 HEAD 已有的历史文档位置出现，位置未变。
  面板入口、FTP/SSH 凭据 0 命中。
- 目录级门禁：`git status --porcelain --ignored` 复核 `!! artifacts/`、`!! .trae/`、`!! TestResults/`、
  `!! src/ClassExland/cipx/`、各项目 `bin/`、`obj/` 仍在索引外；本轮未新增任何未忽略的临时文件
  （反证实验用的备份放在 `/tmp`，不在仓库内，且已从备份完整还原）。
- 结论：凭据 NO_HARDCODED_CREDENTIALS、隐私 NO_PERSONAL_INFO 两条门禁维持不变；
  第 3 节记录的 **git 历史 PII 残留仍是未闭环项**，等用户定调，本轮仍未执行任何历史重写。

