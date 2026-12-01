# 上传待审、人工发布（publishMode）

> 状态：已实现（服务端 `server/remote-station/`）
> 适用：远程站 `upload.php` / `index.php` / `lib.php`
> 相关协议：`docs/REMOTE-SYNC.md`、`docs/PROTOCOL-CORE-SYNC.md`

## 1. 目标

客户端上传配置时，**不直接改变线上快照**，而是进入「待审队列」；
管理员在管理页确认 diff 并点「采用」后才生成新版本（bump `version`、刷新 `etag`/`updated_at`）。
这样误改、半成品、多人同时改都不会秒级下发给所有班级。

`publishMode` 是站点级配置：

| 值 | 行为 |
| --- | --- |
| `review`（默认） | 任何上传都只进 pending 队列，返回 **202**；`head` / `version` / `etag` / manifest 全程不变 |
| `auto` | 保持旧行为：`base === head` 时 fast-forward 立即发版（HTTP 200）；`base` 不一致时按 `upload_policy` 处理（409 进待审 / 强制接受） |

配置存在 `data/config.php`，通过 `cx_load_config()` 读出；缺字段时按 `review` 处理（安全默认）。
管理页「客户端上传与冲突」卡片可切换，保存后写入 `publishMode`。

## 2. 状态机

```
                     ┌────────────────────────────────────────────────┐
  客户端轮询 manifest │ 已发布快照 (state.devices[D])                   │
  ← version/etag ────┤ files/core, version, etag, updated_at           │
                     └───────────────▲────────────────────────────────┘
                                     │ cx_publish_files()：写 state + bump version
                                     │ cx_commit_snapshot()：写 history 新 commit
                     ┌───────────────┴────────────────┐
                     │ pending_accept（管理页「采用」） │
                     └───────────────▲────────────────┘
                                     │
   upload.php (review)               │        pending_reject（「丢弃」）
   POST /upload.php ──────────► pending[] ─────────────► 删除条目，不建 commit
   202 {pending:true,...}       （只写 history）
```

要点：

1. **上传只写 `history.php`**（blob + `devices[D].pending[]`），不写 `state.php`；
   因此 `manifest.php` 的 `version` / `etag` / `snapshot` 不可能泄露未发布内容。
2. 发布（`pending_accept`）才同时写 `history`（新 commit、`head` 指向新 commit）与 `state`（新快照、`version`、`etag`、`updated_at`）。
3. 拒绝（`pending_reject`）只从 pending 数组移除，不碰 `state`。
4. 客户端下一次轮询 manifest 才看到新 `version`，随后按新 head 走正常同步；
   待审期间客户端继续拿到旧快照（这是预期行为）。
5. 代码审查结论：`state.php` 的写入点只有——管理页显式发布/编辑/回滚（`cx_publish_files`）、
   指令队列与设备选择、设备自动登记、manifest 心跳（只写 `last_seen`/`requests`）、`api.php` 回滚。
   唯一读上传内容并可能发版的客户端入口是 `upload.php`，review 模式下它已不再调用 `cx_publish_files`；
   `manifest.php` 本身从不写 `files`/`version`/`etag`，所以不会泄露未发布内容，无需改动。

## 3. 请求与响应（review 模式）

请求体与 `auto` 完全一致，校验规则（白名单 `cx_is_allowed_key()`、JSON 合法性、禁止键、2 MB 上限、签名）**没有任何放宽**：

```http
POST /upload.php?device=初一2班
Authorization: Bearer <token>
X-ClassExland-Signature: <hex(hmac_sha256(secret, body))>
Content-Type: application/json

{"base":"<上次 head>","device":"初一2班","message":"调整铃声",
 "files":{"bell.json":"{...}"},
 "core":{"settingsJson":"{...}","settingsBaseHash":"...","profiles":{},"layouts":{}}}
```

响应（首次上传 / 有新内容）：

```http
HTTP/1.1 202 Accepted
Content-Type: application/json; charset=utf-8
Cache-Control: no-store

{
  "pending": true,
  "pendingId": "9f1c…（sha256，64 位 hex）",
  "head": "<当前已发布 head，未变>",
  "version": "<当前已发布 version，未变>",
  "device": "初一2班",
  "files": ["bell.json", "duty.json"],
  "diff": {"bell.json": "--- bell.json\n@@ …"},
  "core": {"settingsJson": true, "profiles": [], "layouts": []},
  "message": "已进入待审队列，等待管理页发布"
}
```

- `diff` 是「已发布快照 → 本次上传」的文本 diff（`cx_text_diff()`），无变化时是 `{}`（JSON 对象，不是数组）。
  本次上传没有包含、但线上已有的文件会以 `+++ （已删除）` 出现在 diff 里（发布是整份快照替换）。
- `diff` 的键可能是 `core.settingsJson` / `core.profiles.X.json` / `core.layouts.Y.json`。
- `files` 只列插件文件名（与 200 响应的 `files` 一致）；core 变化看 `diff` / `core`。
- **客户端契约**：`202` 表示「已受理、等待管理员发布」，不是失败，不要立即重试或回退本地配置；
  下次轮询拿到的 `version` 仍是旧值，直到管理员点「采用」。

错误码与 `auto` 相同：`400 invalid_json / invalid_files / no_files / invalid_device_name`、
`401 unauthorized / bad_signature`、`413 body_too_large`、`429 too_many_devices`、`500 *_write_failed`。

### 与 auto 模式的返回码对照

| 场景 | `auto` | `review` |
| --- | --- | --- |
| `base === head`（fast-forward） | 200，生成新 commit + 新 version | **202**，只进 pending |
| `base` 不一致 + `upload_policy=review` | 409 conflict，进 pending | 202（pending 语义相同，`pendingId` 字段名不同：409 用 `pending`） |
| `base` 不一致 + `upload_policy=auto` | 200，强制发版 | 202（`upload_policy` 在 review 下不生效） |
| 校验失败 | 400 | 400（完全一致） |

## 4. 待审去重规则

`cx_pending_enqueue()`（`upload.php`，review 分支与 409 冲突分支共用）：

1. 把摊平快照（插件文件 + core 命名空间键）转成 `name => sha256(原文)` 的 `tree`，`ksort` 排序。
2. 遍历该设备已有 `pending`，若某条的 `tree` 与本次 **逐键逐值完全相同**（即内容完全一致），
   直接返回该条目的 `id` 与已有 `diff`，**不追加新条目**。
3. 否则新建条目：`id = sha256(device + base + json_encode(tree) + microtime(true))`。
   `microtime` 保证不同时间、相同内容的两次上传（若中间已发布或已丢弃）不会撞 id。
4. 去重只针对「仍在队列中」的条目；发布或丢弃后再次上传会生成新条目（可能需要重新审）。

客户端重试（网络超时重发同一份内容）因此不会刷屏，返回的 `pendingId` 也保持不变，便于客户端日志对齐。

## 5. 管理页操作

1. 登录管理页 → 选择设备 → 「客户端上传与冲突」卡片。
2. 待审条目显示：条目 id、**设备**、**时间**（`at`）、**提交说明**（`message`）、**变更文件数**（`count(diff)`）、base 前 8 位。
3. 展开可看每个文件的 diff。
4. 点「采用这次上传」：写 blob（若缺）、生成新 commit（`parent = 当前 history head`）、
   `head = 新 commit id`、`version = cx_new_version()`、`updated_at` 刷新、`etag` 重算；随后把该条从 pending 移除。
   审计日志：`pending-accept`，note 中包含 `pending=<id前10>`、`commit=<id前10>`、`version=<新版本>`。
5. 点「丢弃」：只移除条目，审计日志 `pending-reject`，当前快照与版本不变。
6. 发布按钮上方提示「发布后将生成新版本，所有客户端下次轮询会同步」。

> 发布失败（history 或 state 写盘失败）会补偿回滚内存态并保留 pending，页面提示失败原因，不会留下半发布状态。

## 6. 回滚与降级

- 发布后的回滚与原来一致：管理页历史列表「回滚」或 `api.php?resource=rollback`，
  回滚本身也是一条新提交，可再滚回来。
- 误把模式改成 `auto`：待审条目不会丢，切回 `review` 后仍可在管理页发布/丢弃。
- 想彻底退回旧行为：管理页把发布模式选成「自动发布」，或在 `data/config.php` 写入 `"publishMode": "auto"`。
  （没有该字段时默认 `review`，即升级后默认需要人工发布；这是刻意的安全默认。）
- API 手动回滚（`api.php`）与原来的 `upload_policy=auto` 一样会直接发版，属于管理员/令牌持有者的显式操作，
  审计记为 `api-rollback`；`publishMode` 只约束 `upload.php` 的上传路径。

## 7. 实现索引

| 位置 | 内容 |
| --- | --- |
| `lib.php` `cx_default_config()` | 新增 `publishMode => 'review'` |
| `lib.php` `cx_publish_mode(array $config): string` | 解析 `review` / `auto`，缺省/非法值归一到 `review` |
| `upload.php` 顶部注释 | 说明两种模式 |
| `upload.php` review 分支 | 202 响应、`cx_log_request('upload-review', 202, …)` |
| `upload.php` `cx_pending_enqueue()` | 入队 + 去重 + diff，只写 history |
| `index.php` `policy_save` | 同时保存 `publishMode`，日志带两个策略 |
| `index.php` `pending_accept` | 发布链路 + 失败补偿 + 日志带版本号 |
| `index.php` 待审卡片 | 设备/时间/说明/变更文件数 + 发布提示 |

## 8. 验证

服务器上（本机无 PHP）：

```bash
cd /path/to/remote-station
php -l lib.php && php -l upload.php && php -l index.php
```

冒烟（review 模式，`base` 直接取 manifest 返回的 `head`）：

```bash
TOKEN=<api_token>
BASE=$(curl -s -H "Authorization: Bearer $TOKEN" "https://<host>/manifest.php?device=默认设备" | python3 -c 'import sys,json;print(json.load(sys.stdin)["head"])')
BODY=$(printf '{"base":"%s","device":"默认设备","message":"review 冒烟","files":{"bell.json":"{\\"Enabled\\":true}"}}' "$BASE")
curl -s -i -X POST "https://<host>/upload.php?device=默认设备" \
  -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  --data-binary "$BODY"
```

期望：`HTTP/1.1 202`，body 含 `"pending":true`、`"pendingId"`、`"head":"<与 BASE 相同>"`；
随后再请求 manifest，`version` / `etag` 与上传前一致。
重复执行同一条 curl（内容不变）应返回**同一个** `pendingId`。

管理页点「采用」后再拉 manifest，`version` 变化、`snapshot.pluginConfigs["bell.json"]` 为新内容。

自动化：`python3 tools/test_upload_review.py -v`
（纯逻辑状态机 + 源码契约；真机集成用例需显式设置 `CX_STATION_URL` / `CX_STATION_TOKEN` 才运行，否则标 skip）。
