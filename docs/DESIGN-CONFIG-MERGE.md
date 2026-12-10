# 配置同步的版本化与三方合并设计

> 2026-12-02 起草。目标版本 `1.0.0.28`。
> 现状问题：客户端只有「本地脏 / 干净」布尔值，云端有新版本就**整份覆盖**；
> 没有共同祖先、没有逐文件 diff、没有冲突概念，所以旧快照能静默盖掉新配置。

## 1. 不变量（设计必须保证）

1. **任何本地改动都不会被静默丢弃**：要么留在本地，要么作为候选/提交进云端，要么进冲突文件。
2. **只有「相对共同祖先真的变了」的内容才允许写入**：本地没变、远端变了 → 应用远端；本地变了、远端没变 → 保留本地；两边都变 → 合并或冲突。
3. **每次应用都可回滚**：应用前逐文件 diff 备份；提交有 parent，可回退。
4. **冲突绝不自动“选一边”**：写入 `conflicts/` 并通知，管理页可逐文件选择。
5. **单写者纪律**：宿主运行期间，档案（`Profiles/YBH.json`）只由宿主写；
   外部改文件必须先退出宿主，或由插件在保存前做「磁盘哈希是否变化」检查。

## 2. 数据模型（服务端已有雏形，补齐语义）

- **blob**：单个文件的原文，按 SHA-256 存。
- **tree**：`文件名 → blob 哈希` 的映射（当前 `cx_tree_hash` 已接近）。
- **commit**：`{id, parent, tree, device, message, created_at, merge_of?}`。
  - `id` 是提交哈希，**排序与比较一律用 id，不用时间戳字符串**。
  - `merge_of` 记录这次提交合并了哪两个 commit（base + remote），供审计。
- **head**：设备当前提交 id（已有）。
- **base**：客户端上次成功应用的 commit id（新增显式字段；现在只有 version/etag）。
- **pending**：待审队列（已有），但语义改为「候选提交」：带 `base`、`tree`、`diff`。

## 3. 同步算法（客户端执行，服务端只存结果）

每次轮询：

```
base   = state.AppliedCommitId          // 上次应用的提交
baseT  = 上次应用时的 per-file hashes   // 已有 LocalHashes
local  = 当前磁盘文件
remote = manifest.snapshot（head 的 tree）
```

对每个文件计算两侧变化：

| local vs base | remote vs base | 动作 |
|---|---|---|
| 未变 | 未变 | 不动 |
| 未变 | 变了 | 应用远端 |
| 变了 | 未变 | 保留本地（稍后上传候选） |
| 变了 | 变了且 local==remote | 视为已一致，只更新基线 |
| 变了 | 变了且不同 | **三方合并**（见 §4） |
| 本地删除 | 远端未变 | 保留删除（上传候选） |
| 本地删除 | 远端改了 | 冲突：保留远端 + 记录删除冲突 |
| 未变 | 远端删除 | 删除本地（先备份） |
| 本地新增 | 远端新增同名但不同 | 三方合并或冲突 |

合并完成后：

- 若本地仍有相对 `remote head` 的改动 → 以 `base = remote head` 上传**候选提交**；
  服务端 fast-forward 或进 pending。
- 若合并产生冲突 → 冲突文件写入 `Backups/conflicts/<commit>-<file>`，
  本地保留「可合并的部分 + 冲突键的本地值」，并通知「N 个文件已合并，M 处冲突待处理」。
- 应用顺序：先写 `RemoteStateStore` 的 `AppliedCommitId` 与基线，再写文件？
  **必须先写文件成功、再更新基线**；失败则整体回滚（已有 ApplyFile 原子写 + 备份）。

## 4. JSON 三方合并规则（纯函数，可单测）

新增 `ConfigMergePolicy.Merge(baseJson, localJson, remoteJson)`：

1. **对象**：按 key 递归。
   - 只有 local 改 → 取 local。
   - 只有 remote 改 → 取 remote。
   - 两边改成相同值 → 取值。
   - 两边都改且不同 → **冲突键**，记录路径（如 `Targets.晚间食.Scale`）。
2. **数组**：**整体原子**（不按元素合并），除非元素有稳定 id 且明确配置为可合并。
   - 理由：课表槽位、值日分组、活动列表顺序与索引语义强，按元素合并风险更高。
3. **标量**：同对象规则。
4. **类型变化**（对象↔数组/标量）：冲突。
5. 输出：
   ```csharp
   record MergeResult(string MergedText, IReadOnlyList<string> ConflictPaths, bool HasConflicts);
   ```
6. 冲突时的合并文本：冲突键保留 **local** 值（不丢本机），
   同时在 `Backups/conflicts/` 存一份完整 remote 原文，管理页可 diff 后选择。

纯函数不读写磁盘、不碰宿主，便于覆盖：
- 键路径不相交 → 合并成功；
- 同键不同值 → 冲突；
- 数组元素变化 → 整体替换/冲突；
- `null` 与缺失键的区分（JSON 里显式 null 视为值）。

## 5. 空基线 / 首次安装

- `base` 为空（新设备/状态丢失）：
  1. 不直接应用远端；
  2. 先把本地文件作为候选提交上传（`base = ""` → 服务端登记为 pending，不自动发布）；
  3. 由管理页决定「采用云端 / 采用本机 / 逐文件合并」。
- 若本地是**全默认配置**（可识别：与内置默认模板哈希一致）→ 可直接应用远端，无需人工。
  这一条可选，先按保守策略：一律进待审。

## 6. 单写者纪律（档案被内存覆盖的根治）

现状：宿主把 `Profiles/YBH.json` 缓存在内存，`BellProfileWriter.SaveProfile()` 会用旧内存覆盖磁盘。

代码侧：
- `BellProfileWriter` 在 `SaveProfile()` 前记录「加载时的文件哈希」；
  若磁盘哈希已变化 → **跳过保存**，审计写「磁盘已被外部修改，跳过回写，请重启宿主」。
- 远程应用写档案后，调用宿主的档案重载（若可用）；否则标记「需重启」，
  不允许在未重载的情况下继续 `SaveProfile()`。

操作侧（已写入 `BELL-RULES.md`）：
- 改时间表/档案前必须退出 ClassIsland；
- 或通过管理页下发的「应用并重载」命令，由插件在宿主内完成写入。

## 7. 服务端改动（PHP）

- `upload.php`：
  - 强制 `base`（提交 id）；`base` 不是当前 head → 409 + 候选（已有）；
  - 接受 `merge_of` 字段，写入 commit 元数据；
  - 候选提交去重（tree 相同复用，已有）。
- `manifest.php`：返回 `commitId`（head 的完整 id）、`baseHashes`（已有）；
- `index.php`：候选页显示「base / remote / 合并结果」三栏 diff，提供
  「采用云端 / 采用候选 / 逐文件选择」。
- `lib.php`：`cx_new_version` 保留给人看；比较与合并一律用 commit id。

## 8. 客户端改动清单

| 文件 | 改动 |
|---|---|
| `Features/Remote/ConfigMergePolicy.cs`（新） | JSON 三方合并纯函数 + 冲突路径 |
| `Features/Remote/RemoteSyncModule.cs` | 用逐文件决策替换整份覆盖；合并后按需上传候选 |
| `Features/Remote/RemoteStateStore.cs` | 新增 `AppliedCommitId`、`LastMergeReport`；基线只在文件写成功后更新 |
| `Features/Remote/RemoteModels.cs` | `RemoteManifest` 增加 `CommitId`；`SyncReport` 增加合并/冲突计数 |
| `Features/Bell/BellProfileWriter.cs` | SaveProfile 前做磁盘哈希检查，外部改过则跳过 |
| `Features/Remote/RemoteNotificationService.cs` | 新增「已合并 N 个文件，M 处冲突」通知 |
| 设置页/看板 | 显示最近一次合并报告与冲突文件入口 |

## 9. 验收标准

1. 构造三组文件（base/local/remote）：
   - 不相交键修改 → 合并后两边修改都在；
   - 同键不同值 → 冲突路径准确，local 值保留，remote 原文在 conflicts/；
   - 本地改、远端未改 → 本地不被覆盖，且作为候选上传。
2. 空基线 + 本地有配置 → 不上传覆盖、不应用覆盖，进待审。
3. 宿主运行中外部改档案 → `BellProfileWriter` 跳过回写并审计。
4. 全量单测（现有 429 + 新增 ≥ 12）通过；两班 `verify_classroom_config.py` 全绿。
5. 真实两班跑一轮：19 改一个键、20 改另一个键，互相同步后两处修改都在。

## 10. 分阶段

- **P0（1.0.0.28）**：逐文件三方决策 + 冲突不落盘 + `AppliedCommitId` + 空基线待审。
  先不做 JSON 深度合并：两边都改同一文件时直接冲突（保守但安全）。
- **P1（1.0.0.29）**：JSON 深度合并 + 冲突路径 + 管理页三栏 diff。
- **P2**：可选的共享配置 + 设备覆盖层（19/20 共用一份基础配置、各自覆盖提示音等）。
  当前两班是独立快照，不急于做。
