# ClassExland 双通道插件发布与远程自动更新设计

## 目标

1. **插件市场路线**：以 ClassIsland 官方 PluginIndex 格式发布，客户端可通过内置插件市场更新。
2. **自建远程路线**：现有远程服务器下发签名更新清单，教室端下载、校验、暂存，在安全窗口内完成目录切换与重启。
3. 两条路线发布同一个 `1.0.0.22` cipx，SHA256 一致。

## 宿主约束

- ClassIsland 2.0.0.2 没有公开插件热替换/卸载 API。
- `IPluginMarketService.RequestDownloadPlugin(id)` 只发起市场下载；安装/更新后需要重启。
- `AppBase.Current.Restart(bool quiet)` / `Stop()` 可正常重启或停止应用。
- Windows 运行中 DLL 通常锁定，不能直接覆盖。
- 安装目录应从 `IPluginService.LoadedPlugins` 的 `PluginInfo.PluginFolderPath` 获取，配置目录不能用于替换 DLL。

## 自建更新架构

```text
PluginUpdateService 后台循环（启动后 90 秒首次，之后每 5 分钟醒一次；按 6 小时节流）
        │
        ▼
PluginUpdateService.CheckAsync / UpdateAsync(apply:true, restartNow:false)
        │  GET update.php（Bearer + 响应 HMAC）
        ▼
下载 cipx → SHA256 → ZIP/manifest/入口程序集校验
        │
        ▼
同卷暂存目录 + 状态 Stage=Staged（到此为止，绝不自动应用）
        │
        └─ 人工显式触发（设置页「应用并重启」/ 看板 / plugin.update --restart now）
                              │
                              ▼
                       外部 Updater：等待宿主退出 → 改名备份 → 换目录 → 失败回滚 → 重启
```

### 自动更新档位（2026-12-01 定稿）

- **默认全自动**：后台节流检查 → 自动下载校验解包暂存 → 在安全窗口自动应用并重启 ClassIsland。
- 安全窗口沿用 `UpdateWindowPolicy`：课中、预备铃前 60 秒内不重启；只在课间/放学执行。
  自身会再复核一次状态，窗口关闭就取消并等待下一轮（后台每 60 秒补一次）。
- 设置项（配置目录 `update-options.json`，均默认开）：
  - `AutoApply`：发现新版本后自动应用并重启；关掉就只暂存，等人工点「应用并重启」。
  - `AutoCheck`：后台自动检查（6 小时一次）；关掉只能手动检查。
  - 另保留 `plugin-update.disabled` 标记文件作为运维级总开关。
- 远程未配置、缺 HMAC 或 `remote.disabled` 时，自动检查安静跳过，不写 Failed 噪声。
- 上次停在 `Applying` 的残留状态在启动时收敛：已加载版本等于目标版本 → `Succeeded` 并补发一次通知；
  否则 → `Failed` 并提示检查 `Backups`。


### 外部 Updater

新增独立 `ClassExland.Updater` 控制台项目，打包进 cipx。更新时将其 DLL/deps/runtimeconfig 复制到插件目录外的临时目录，用 `dotnet ClassExland.Updater.dll` 启动，避免运行中的更新器锁定待替换目录。

Updater 只做：

- 等待指定 PID 正常退出，不强杀。
- 同卷目录重命名切换。
- 失败回滚。
- 使用原 ClassIsland 可执行文件和参数重启。

### 安全窗口

- `OnClass`、`PrepareOnClass`：禁止应用。
- `NextPrepareBell` 前 60 秒内：禁止应用。
- 仅在 `Breaking`、`AfterSchool` 或显式远程立即更新时应用。
- 重启前再次复核状态；状态变化则取消。

## 更新协议

### GET `update.php`

```text
GET /remote/update.php?device=<设备名>&current=<版本>&channel=stable&pluginId=yibianhui.classexland
Authorization: Bearer <token>
```

响应：

```json
{
  "ok": true,
  "pluginId": "yibianhui.classexland",
  "channel": "stable",
  "device": "志成十九",
  "currentVersion": "1.0.0.21",
  "latestVersion": "1.0.0.22",
  "minSupportedVersion": "1.0.0.21",
  "updateAvailable": true,
  "downloadPath": "/remote/downloads/classexland/1.0.0.22/ClassExland.cipx",
  "downloadUrl": "https://classisland.yibianhui.cn/remote/downloads/classexland/1.0.0.22/ClassExland.cipx",
  "sha256": "<64 hex>",
  "size": 428472,
  "releaseUrl": "https://github.com/yiwubianjihui/classexland/releases/tag/1.0.0.22",
  "publishedAt": "<ISO8601>",
  "cohort": "enrolled",
  "rollback": [],
  "message": "发现新版本"
}
```

- 响应头 `X-ClassExland-Signature` 对最终 JSON 原始字节做 HMAC-SHA256。
- 更新端点强制要求服务端配置 HMAC，未配置则 503。
- `downloadPath` 供客户端拼接当前 `ActiveServerUrl`，解决域名停解析但 IP 可用的问题。
- 静态下载不携带 Bearer，避免令牌进入下载日志。

### 状态机

`Idle / Checking / Available / Downloading / Staged / RestartPending / Applying / Succeeded / Failed / Disabled`

- `Staged`：已下载校验并暂存，等待人工应用（自动应用关闭时停在这里）。
- `RestartPending`：已暂存但当前不在安全窗口，等课间/放学自动应用（自动应用打开时的常态）。
- 状态持久化到插件配置目录下的 `plugin-update-state.json`，只存版本、哈希、阶段、路径摘要、
  最近检查时间（`LastCheckedAt`，用于跨重启节流）和时间，不存令牌。

## 远程命令

- `plugin.check`：只读检查，不下载。
- `plugin.update`：写操作、高危命令；必须 `Apply=true` 且 `confirm=yes`。
  - `restart=auto`（默认）：下载、校验、暂存；随后按 `AutoApply` 开关决定是否在安全窗口自动应用。
  - `restart=now`：用暂存包立刻应用并请求重启（忽略安全窗口）。
- `plugin.status`：返回当前版本、远端版本、更新阶段、`staged`/`restartPending`、`autoApply`/`autoCheck`、上次错误与 `lastCheckedAt`。

## 插件市场路线

- Release tag 必须为 `1.0.0.22`，不能带 `v`。
- CI 同时接受 `v*` 与数字 tag，但数字 tag 严格等于 csproj/manifest 版本。
- Release 资产：
  - `ClassExland.cipx`
  - `SHA256SUMS`
  - `MD5SUMS`
  - `update.json`（发布级清单，含顶层 `version`/`sha256`/`size` 与 `versions` 表）
- Release 正文必须包含插件市场要求的校验块（CI 由 CHANGELOG 对应版本段落 + MD5 生成 `cipx/RELEASE_NOTES.md`）：
  `<!-- CLASSISLAND_PKG_MD5 {"ClassExland.cipx": "<md5>"} -->`
- PluginIndex 清单字段（按官方文档，见 `tools/verify_release_assets.py` 的强校验列表）：
  - `id/name/description/entranceAssembly/apiVersion/version/author`
  - `repoOwner/repoName/assetsRoot/artifactName/readme/icon/supportedOSPlatforms`
  - `assetsRoot` 必须是 `<默认分支>/<插件项目相对路径>`：本项目为 `main/src/ClassExland`
    （索引生成器据此读取该目录下的 `README.md` 与 `icon.png`）。
  - 不要写官方文档未定义的 `tagPattern` 字段。
- 清单提交到 `ClassIsland/PluginIndex` 的 `index/plugins-v2/yibianhui.classexland.yml` 并发起 PR。

## 回滚

- 应用前将当前插件目录重命名为 `Backups/plugin-update/<timestamp>-<version>`。
- 切换失败或启动失败时恢复旧目录。
- 更新清单保留最近 3 个可回滚版本及 SHA256。
- 回滚版本本身也生成新提交/新记录，不删除历史。

## 验证清单

- 401/405/错 HMAC/损坏包/超大包/路径穿越/错误插件 ID。
- 同版、升级、降级、预发布版本边界。
- 上课期间延迟、临近预备铃延迟、重启前状态突变。
- 替换失败回滚、启动失败回滚、重复更新幂等。
- 配置目录保留，插件目录只替换程序文件。
- 插件市场 tag、MD5、SHA256、update.json 与 cipx 一致。
