# 预备铃前 60 秒提示音（PreNoticeSound）

## 背景

`BellMomentKind.PreClassNotice` 是插件时间轴上「预备铃前 60 秒」的那条事件
（`BellConstants` / `BellTimelineCalculator` 生成，`PreNoticeLeadSeconds` 默认 60）。
在 19 班需要一个独立的语音提示音；20 班保持静默。此前该事件只发一条通知文案
（`BellNotificationProvider`），没有声音。

本功能只给 `PreClassNotice` 增加一段可选的独立音频，**不改变**预备铃本体
（`PrepareBell` → `BellSoundService.PlayBell()`）的声音，也不改变通知文案行为。

## 触发点

```text
BellTimelineService.Fire(moment)             // src/ClassExland/Features/Bell/BellTimelineService.cs:456
  case BellMomentKind.PreClassNotice:
      _sound.PlayPreNotice();                // 不切换虚拟状态
```

- 复用现有的时间轴分发（`ILessonsService.PostMainTimerTicked` → `FireDue` → `Fire`），
  **没有新增计时器**。
- 状态推导 `SeedStateFromHistory` 补历史时不触发声音，只有实时到点才响。
- 通知文案仍由 `BellNotificationProvider` 独立处理，互不影响。

## 配置字段（bell-options.json）

| 字段 | 类型 | 默认 | 说明 |
| --- | --- | --- | --- |
| `PreNoticeSoundEnabled` | bool | `false` | 总开关，关闭时完全不做路径解析、不播放 |
| `PreNoticeSoundPath` | string | `""` | 音频路径；绝对路径直接用，相对路径相对插件配置目录 |
| `PreNoticeVolume` | double | `0.8` | 0–1，越界在读写两侧都会夹紧 |

字段位于 `BellSettings` 的 `BellOptionsDto`（`src/ClassExland/Features/Bell/BellSettings.cs`），
PascalCase 直接序列化，与 `BellVolume` / `BellSoundPath` 风格一致。

## 相对路径规则

`BellSoundService.ResolvePreNoticePath()`：

1. `PreNoticeSoundEnabled == false` → 返回 `null`（不解析、不播放）；
2. `PreNoticeSoundPath` 为空/空白 → 返回 `null`；
3. `Path.IsPathRooted(path) == true` → **原样返回**；
4. 否则 → `Path.Combine(IPluginPaths.ConfigDirectory, path)`。

因此 `"sounds/pre-notice.mp3"` 解析为
`<插件配置目录>/sounds/pre-notice.mp3`，即
`data/Config/Plugins/yibianhui.classexland/sounds/pre-notice.mp3`。

配置目录来自 DI 注入的 `IPluginPaths`（`src/ClassExland/Contracts/Contracts.cs:111`），
与 `bell.json`、`bell-options.json` 同源。

## 19 班 / 20 班差异

| 项目 | 19 班 | 20 班 |
| --- | --- | --- |
| `sounds/pre-notice.mp3` | 已放置（86567 B） | 已放置（同文件） |
| `PreNoticeSoundEnabled` | `true` | `false` |
| `PreNoticeSoundPath` | `sounds/pre-notice.mp3` | `sounds/pre-notice.mp3` |
| `PreNoticeVolume` | `0.8` | `0.8` |
| 行为 | 预备铃前 60 秒响提示音 | 静默（文件在场但开关关闭） |

两班的 `bell-options.json` 其它字段完全保持不变。

## 失败降级

- 开关关闭 / 路径为空：静默返回，不写错误日志。
- 文件不存在：`LogInformation` 后返回，不抛异常。
- 宿主未提供 `IAudioService`：只告警一次，之后静默。
- 读取音频流或播放异常：`LogWarning` 后吞掉。
- 任何情况下 `PlayPreNotice()` 都不会向 `BellTimelineService` 抛出异常，
  避免宿主因插件回调异常而禁用插件。

## 手动验收

1. 确认 19 班：
   `D:\我的文档\教学喵喵包\ClassIsland-19\data\Config\Plugins\yibianhui.classexland\sounds\pre-notice.mp3` 存在；
   同目录 `bell-options.json` 中 `PreNoticeSoundEnabled` 为 `true`。
2. 启动 19 班 ClassIsland，触发一次预告（可临时把 `PreNoticeLeadSeconds` 调小或等待课间），
   应在预备铃前 60 秒听到提示音，随后预备铃本体声音、通知文案保持原样。
3. 确认 20 班同路径文件存在但 `PreNoticeSoundEnabled` 为 `false`，同一时点**无**提示音，
   其余铃声/通知不受影响。
4. 把 19 班的 `PreNoticeSoundPath` 改成不存在的文件名，验证流程不中断、日志只有一条 info。
5. 回退：把 `PreNoticeSoundEnabled` 改为 `false` 即可，无需删除音频文件。

## 相关测试

`tests/ClassExland.Tests/BellPreNoticeSoundTests.cs`：

- 相对路径解析到 `ConfigDirectory/sounds/pre-notice.mp3`；
- 开关关闭时不解析（返回 `null`）；
- 路径空白时返回 `null`；
- 绝对路径原样返回；
- 音量越界夹到 0–1；
- 配置字段可保存并重新读取。

测试不加载音频设备、不实际播放。
