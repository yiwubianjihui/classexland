# 站点快照清单（2026-12-11）· 不含源码

> 本文件**只有清单，没有任何服务器文件内容**。仓库是公开仓库，服务器端 PHP 源码不入库。
> 原始快照（`download/index.php`、`remote/index.php`、`index.html` 三个文件与拉取/扫描脚本）留在
> 本机 `artifacts/site-snapshot-20261211/`，该目录由 `.gitignore:22`（`artifacts/`）排除，
> 任何时候 `git status` 都不应出现它。需要复核源码时按下面的 SHA256 重新拉取比对，不要提交。

## 拉取方式与边界

- 通道：既有只读 FTP（宝塔面板站点目录），**只下载、不上传、不改线上任何文件**。
- 远端根：`/www/wwwroot/classisland.yibianhui.cn`（域名 `classisland.yibianhui.cn`；
  该 IP 已存在于 `docs/HANDOVER-20261204.md`、`docs/HANDOVER-20261211.md`，本次未新增暴露面）。
- 拉取脚本：`artifacts/site-snapshot-20261211/pull_site_snapshot.py`（凭据从本机环境/配置读取，未写入文件与清单）。
- 拉取时间：2026-12-11 00:43（本地 UTC+8）。
- 校验：拉取后本机重算 SHA-256，与远端 `sha256sum` 输出逐条一致（见下表，两列相同）。

## 清单

| 远端路径 | 快照内文件名 | 字节 | 服务端 mtime | SHA-256（远端=本机） | 拉取时间(本地) |
| --- | --- | --- | --- | --- | --- |
| `download/index.php` | `download__index.php` | 7,561 | 2026-12-06 22:47 | `afcec4f2781934e74c81155ee1fdf52a7b58ddcb14ec550b59ee3384ccbeec7e` | 2026-12-11 00:43:31 |
| `remote/index.php` | `remote__index.php` | 64,640 | 2026-12-06 22:47 | `15777fff54c2998047622d8db8df6fc38011ccdf1e82175778362baa2eaa82ef` | 2026-12-11 00:43:35 |
| `index.html` | `index.html` | 1,322 | 2026-12-06 22:47 | `893b17d0700a8498fa4688c1d80d798de4c3a0b3a3c0c16323b20a6b18d85897` | 2026-12-11 00:43:35 |

权限位：三个文件均为 `-rw-r--r-- www-data www-data`（0o644）。
快照目录另含 `PULL-MANIFEST.json`（本次拉取的原始记录）与 `SCAN-REPORT.json`（凭据扫描结果）。

## 凭据扫描结论

- 扫描脚本：`artifacts/site-snapshot-20261211/scan_credentials.py`，规则覆盖 FTP/DB 口令、
  API token/密钥、`Authorization` 头、私钥块、HMAC 密钥变量、手机号/身份证等个人信息形态。
- 结论：**NO_HARDCODED_CREDENTIALS**，且不含师生个人信息。自动规则确实命中过（`hmac-secret-word` 在
  `remote/index.php` 命中 319 处），逐条人工复核后全部是**标识符名** `hmac_secret` 与 UI 文案
  （「签名密钥」等中文标签），没有可用凭据值；自动化判定 `FOUND_CREDENTIALS` 已被人工结论取代。
- 已知凭据（面板登录口令、签名密钥、管理员口令、SSH root 口令）逐条比对：三份文件 0 处出现。
  登录校验是 `password_verify(..., $config['admin_password'])`（`remote/index.php:232,583`），
  **哈希只存在于未拉取的 `remote/config.php`**；`config.php` 与 `data/*.php` 都不在拉取范围内。
- 残余风险（记录，不当作本次交付内容处置）：已登录管理员会话页会把 token/HMAC 作为运行时值渲染进 HTML
  （`remote/index.php:922,924` 读取 `remote/config.php`），属服务器运行时行为，与仓库无关。
- 因此**无需**把服务器源码纳入仓库：需要比对线上行为时按上表 SHA-256 重新只读拉取即可。

## 与代码的对应关系（便于按清单定位实现）

- `download/index.php` ↔ 下载中心与 `plugin-index.yml` 的对外展示、`CLASSISLAND_PKG_MD5` 注释块来源。
- `remote/index.php` ↔ 客户端远程同步/指令通道，对应 `src/ClassExland/Features/Remote/`
  与 `docs/PROTOCOL-CORE-SYNC.md`、`docs/REMOTE-SYNC.md`。
- `index.html` ↔ 远程管理入口页（登录后的看板壳），对应桥接页 `Features/Bridge/LoopbackWebHost` 之外的服务端侧。
