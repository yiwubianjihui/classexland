# 部署证据索引 v1.0.0.21 / 20261130

- 证据用途：`main + release/1.0.0.21`；本次仅在当前分支写文件，未执行分支融合、提交、推送、部署或 bat。
- 来源目录：`D:\工作区\CI-deploy-log`
- 生成时间：`2026-11-30T13:36:35+08:00`
- 脱敏工具：`tools/sanitize_deploy_evidence.py`，SHA256 `7361a8b40231c653b3309b0075e15dafb786c4e4fff187cb9c9661cbd2f9c7af`
- 原始师生提示、YBH/merge 备份及凭据配置均未复制；排除项只保留元数据和 SHA256。

## 复跑

```bash
python tools/sanitize_deploy_evidence.py
python tools/sanitize_deploy_evidence.py --apply
```

默认 dry-run 不写证据；`--apply` 才会重写本目录。脚本源码或输出出现未解决的疑似敏感内容时拒绝入库。

## 入库清单

| 证据文件 | 来源 | 来源修改时间 | 日志时间范围 | 来源 SHA256 | 脱敏后 SHA256 |
| --- | --- | --- | --- | --- | --- |
| `logs/deploy-19.sanitized.log` | `deploy-19.log` | `2026-11-30T09:36:16+08:00` | `2026-11-29T23:18:42 ~ 2026-11-30T09:36:15` | `3de6fd9d20dd5e97ec7becc0b26e5e719d6c23ca1f203b2219db988cb55283b5` | `f3951af54a8f7c478d8594e1042eea8a6450373e760aea514d18fd0b693702e8` |
| `logs/deploy-20.sanitized.log` | `deploy-20.log` | `2026-11-30T08:37:40+08:00` | `2026-11-30T00:03:06 ~ 2026-11-30T08:37:38` | `56b23860ff181857d83308d858ee7a52340d90c12d47a88d8bab3cc35d0a5973` | `02d7f541e461237e11d2b9ec533fae176395929c5e5b822a9980ce66f35bc550` |
| `logs/robocopy-19.sanitized.log` | `robocopy-19.log` | `2026-11-30T09:36:06+08:00` | `2026-11-30T09:36:02 ~ 2026-11-30T09:36:05` | `4dabbac8a64aad8e293f91eabcd7baa85a2203b99b943d7d384de24d8a9c73b5` | `95466f605e62164cda5ecf46d64b47eafb71250632080b39fc7665575c0ccc58` |
| `logs/robocopy-20.sanitized.log` | `robocopy-20.log` | `2026-11-30T08:37:32+08:00` | `2026-11-30T08:37:31 ~ 2026-11-30T08:37:31` | `c37147ec4a75be2327a4aa8848ecee1da163a62bea9a851a47d0476e7e374897` | `fc8c71e029b70ed43f1be68b25ef232e92ff43c96633d3bc52829ae78b48e195` |
| `logs/tips-merge-19.sanitized.log` | `tips-merge-19.log` | `2026-11-30T09:36:08+08:00` | `2026-11-29T23:57:50 ~ 2026-11-30T09:36:06` | `e652cc8cbf089d1a4c48f0ff7d010fcb7b54ddccdb398dd545420507b0427907` | `a58887734f7174580a9392d455b6649ee9928183172a59426f2d00f6ba7ce8d7` |
| `logs/tips-merge-20.sanitized.log` | `tips-merge-20.log` | `2026-11-30T08:37:34+08:00` | `2026-11-30T08:37:30 ~ 2026-11-30T08:37:32` | `ca6bc4ba6de8c74a1ecd220feb9c7c4e9a99bc9cec33c3bb27c6d8463413ebf8` | `2bab9e044a6a21b91936bedc5e44814049671a81263911892c6ebfd587084704` |
| `scripts/19.sanitized.bat` | `19.bat` | `2026-11-30T00:01:22+08:00` | `—` | `f3e8401c350a96a772631bbb7b4c090b6cb7be0f03a723ee8ddf352a4cbe3ad8` | `a42f125717b266b4c3f670af2ec35469189cbcef5e5438434d01a05d68a67fc9` |
| `scripts/20.sanitized.bat` | `20.bat` | `2026-11-30T00:01:22+08:00` | `—` | `d5b3bfca4a5231f2cb491abe713d6b7bc0abcb76a5fdb6bb30a25447a1dd7435` | `cd24e8df34945d7a43da3225d8687ebea009d2a3363ee4fdae7b1258aa0d5f24` |
| `scripts/deploy-process-helper.sanitized.ps1` | `deploy-process-helper.ps1` | `2026-11-29T23:24:58+08:00` | `—` | `855d7cf3a3f47c97b359b38a63498a31096d001c0ca35763b99b4f3d29f8db92` | `855d7cf3a3f47c97b359b38a63498a31096d001c0ca35763b99b4f3d29f8db92` |
| `scripts/merge-class-tips.sanitized.ps1` | `merge-class-tips.ps1` | `2026-11-28T13:06:52+08:00` | `—` | `626e7051507f7ce06626ed57a2a1da338e7931801bb763bb8aedc5a011bcb21a` | `626e7051507f7ce06626ed57a2a1da338e7931801bb763bb8aedc5a011bcb21a` |

## 排除清单

| 来源文件 | 原因 | 来源修改时间 | SHA256 |
| --- | --- | --- | --- |
| `ClassExland.cipx` | `binary_release_artifact_not_text_evidence` | `2026-11-29T19:21:36+08:00` | `3d07f9de39462c59297f5eab42dfd1efe03d0357c4769853cb8033a8e67a887f` |
| `LuckyPicker-win-setup-1.2.4+26.exe` | `binary_release_artifact_not_text_evidence` | `2026-11-28T13:05:50+08:00` | `961e4b47968be9aaa03092a6b87c96ea4b4208ead56eb584455805daa3b568ed` |
| `SHA256SUMS.txt` | `source_manifest_hash_only_not_copied` | `2026-11-30T00:01:22+08:00` | `2d8e492d61b801f5e35bb5b81b260f7cfbb672dfdf5121b3f3e98ba0ccfc378a` |
| `YBH-19-20261129-235750.merge-bak` | `raw_YBH_merge_backup_exclusion` | `2026-11-29T21:48:14+08:00` | `baabe13d69c04721261882fc1a7047d6e4013f080f9f8fd3a0b447269a886040` |
| `YBH-19-20261130-000248.merge-bak` | `raw_YBH_merge_backup_exclusion` | `2026-11-29T21:48:14+08:00` | `baabe13d69c04721261882fc1a7047d6e4013f080f9f8fd3a0b447269a886040` |
| `YBH-19-20261130-093601.merge-bak` | `raw_YBH_merge_backup_exclusion` | `2026-11-29T21:48:14+08:00` | `baabe13d69c04721261882fc1a7047d6e4013f080f9f8fd3a0b447269a886040` |
| `YBH-20-20261130-083730.merge-bak` | `raw_YBH_merge_backup_exclusion` | `2026-11-29T22:03:36+08:00` | `ee882d508c4eba4bd7aa5c100ae4c8267c2af5dd53c881ce18e76aa9a4378975` |
| `tips-backup-19-20261129-235750.tips.json` | `raw_tips_backup_exclusion` | `2026-11-29T23:57:52+08:00` | `e5f9732bef9c5f9bca5e5c334e1b1b7582367d6542fcbb2be8dda6208fd0d3d3` |
| `tips-backup-19-20261130-000248.tips.json` | `raw_tips_backup_exclusion` | `2026-11-30T00:02:50+08:00` | `d00464860642143bec9097441113da9e374a104cd9ea20a5fe7241506d3d017b` |
| `tips-backup-19-20261130-093601.tips.json` | `raw_tips_backup_exclusion` | `2026-11-30T09:36:02+08:00` | `35ac59e61c26cdc23838b48d9f879ad64be12856784592e5736aca3910bf2c49` |
| `tips-backup-19.stamp.txt` | `raw_tips_backup_exclusion` | `2026-11-30T09:36:02+08:00` | `8e455a38408458f796142d4663f72787ab9abba1365fef8ff28861f17eb7a9a6` |
| `tips-backup-20-20261130-083730.tips.json` | `raw_tips_backup_exclusion` | `2026-11-30T08:37:32+08:00` | `73bcb908652ee0ae9bd7b70b7b1221faa29d901afe508fbef44b960f4c035426` |
| `tips-backup-20.stamp.txt` | `raw_tips_backup_exclusion` | `2026-11-30T08:37:32+08:00` | `d79194187ca2aab9575861254405e5a31706ace0744a75bf588b095ef06c602d` |

### 明确排除但来源目录不存在

- `Credentials.json.bak`：未发现，不复制。
- `Policy.json.bak`：未发现，不复制。
- `remote.json`：未发现，不复制。
- `bridge.json`：未发现，不复制。

## 扫描结果（仅计数，不记录匹配值）

| 类别 | 原始拟入库文本 | 脱敏后拟入库文本 |
| --- | ---: | ---: |
| authorization_basic | 0 | 0 |
| bearer | 0 | 0 |
| credential_assignment | 0 | 0 |
| credential_command_literal | 0 | 0 |
| hmac_assignment | 0 | 0 |
| known_token | 0 | 0 |
| private_key | 0 | 0 |
| student_name | 0 | 0 |
| token_assignment | 0 | 0 |
| url_credentials | 0 | 0 |
| 脱敏工具源码 | 0 | 0 |

- 未解决高风险残留：`0`。
- 未解决学生姓名模式残留：`0`。
- 脚本源码凭据门禁：无凭据脚本快照入库。

## 脱敏规则

- `encoding_normalization`：Decode BOM/UTF-8/GB18030 text and write UTF-8 without BOM; normalize CRLF to LF, strip trailing whitespace and EOF blank lines.
- `structured_payload_redaction`：Replace JSON-like objects/arrays of at least 40 characters in logs with a SHA256-labelled marker; raw tips payloads are not retained.
- `bearer_redaction`：Replace Bearer/Basic authorization values with labelled markers.
- `credential_redaction`：Replace literal password/secret/API-key/private-key/credential assignments, URL userinfo and credential command literals.
- `token_hmac_redaction`：Replace literal token/HMAC/signing-key assignments, CLI values and known token formats; variable references and placeholders are not treated as secrets.
- `student_name_redaction`：Replace personal-name JSON fields, labelled names and common surname+role forms; unresolved name patterns exclude the candidate.
- `user_profile_redaction`：Replace Windows user-profile path components.
- `script_secret_gate`：Exclude a script snapshot if its source contains a suspected literal credential/token/HMAC/Bearer value, even if redaction would be possible.
- `output_residual_gate`：Exclude any candidate whose sanitized output still matches a credential/token/HMAC/Bearer or student-name pattern.
- `backup_exclusion`：Never copy Credentials/Policy/remote/bridge backups, YBH merge backups, tips-backup JSON/stamps, binaries or unallowlisted files; retain metadata and SHA256 only.

## 完整性

- 本目录所有证据、索引和本文的 SHA256 见 `SHA256SUMS.txt`；该清单不包含自身。
- `evidence-index.json` 是机器可读主索引，记录逐文件来源、时间、版本、规则、扫描计数和排除原因。
- 哈希用于完整性与溯源，不代表原始备份已被脱敏或获准入库。
