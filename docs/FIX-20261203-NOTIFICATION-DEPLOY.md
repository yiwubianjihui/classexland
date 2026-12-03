# 2026-12-03 修复：空白蓝底遮罩与部署脚本卡住

## 1. 预备铃 / 摇人广播的空白蓝底

### 现象

预备铃预告、预备铃、LuckyPicker 抽选广播出现约 5 秒的全屏蓝底，没有任何文字；
文字横幅要等蓝底结束后才出来。

### 根因

ClassIsland 的 `MainWindowLine.ProcessNotification()` 只有在
`request.MaskContent.Duration > 0` 时才进入遮罩分支，并在该分支里处理
`OverlayContent`。插件为了“不遮罩”使用了 `NotificationContent.Empty`，
但它的默认 `Duration` 是 **5 秒**——于是宿主照样播了 5 秒空遮罩（蓝色背景、无内容），
之后才显示横幅。

### 修复

新增 `NotificationMaskFactory.OverlayOnly()`：

```csharp
new NotificationContent
{
    Duration = TimeSpan.FromMilliseconds(1),
    IsSpeechEnabled = false,
    SpeechContent = ""
}
```

- `Duration > 0` 满足宿主进入 overlay 分支的条件；
- 1 毫秒短到不可见，不再铺空白蓝底；
- 每个通知新建对象，绝不修改 `NotificationContent.Empty` 这个共享静态实例。

统一替换：预备铃 `BellNotificationProvider`、LuckyPicker `LuckyBroadcastService`、
课堂流程 `ClassFlowNotificationProvider`、值日/活动 `DutyReminderProvider`。

## 2. 部署脚本结束进程后卡住

### 现象

`19.bat` / `20.bat` 打印 “ClassIsland.Desktop.exe 及其子进程已退出” 或
“进程检查通过” 后，窗口不再输出，也没有进入 robocopy。

### 根因与修复

1. **进程查询走 CIM/WMI**：`Get-CimInstance Win32_Process` 每次约 1 秒，
   WMI 服务抖动时可能长时间不返回。`IsRunning` 改为 `Get-Process`（毫秒级），
   `Snapshot` 仍保留 CIM（需要 ParentProcessId 构建进程树）。
2. **控制台快速编辑**：鼠标在控制台里选中文字会暂停所有输出（包括日志写入），
   看起来像卡死。脚本启动时调用 `deploy-process-helper.ps1 -Mode DisableQuickEdit`，
   只关闭当前控制台的快速编辑，不改注册表/全局设置。
3. **日志顺序**：`:Log` 改为先写日志文件、再回显控制台；即使控制台被暂停，
   日志也能看到最后执行到哪一步。

### 验证

- `IsRunning`：运行中的 `powershell.exe` 返回 0，不存在的进程返回 1；
- `DisableQuickEdit` 返回 0；
- `Snapshot` + `WaitIds` 正常；
- 用重命名的 `ClassIsland.Desktop.exe` 假进程跑完整进程阶段：
  优雅结束失败（128）→ 强制结束 → 进程检查通过 → 继续到测试终点；
- U 盘 `ClassExland-v1.0.0.35-部署包` 的 19/20.bat 与 helper 已同步。

## 3. 产物

- 插件：1.0.0.35（自建通道 cipx `b001ab68…`，size 611666）
- 更新通道：latest 1.0.0.35，`update.php` 已验证 `size=611666`、SHA256 `b001ab68…`
- GitHub Release `1.0.0.35` 已发布 cipx + SHA256SUMS；CI 构建哈希 `185d697d…`，
  与自建通道字节不同但版本/功能一致
- U 盘：`H:\ClassExland-v1.0.0.35-部署包`（19/20.bat 与 helper 均已修复）
