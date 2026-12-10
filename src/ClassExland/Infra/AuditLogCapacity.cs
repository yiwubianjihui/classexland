namespace ClassExland.Infra;

/// <summary>
/// audit.log 的容量上限与轮转。
///
/// 这个文件有两个写入方：<c>RemoteAuditLogger</c>（每次远程同步的动作与结果）与
/// <c>CommandAudit</c>（每条 CLI/桥接命令，含只读）。两边原来都只有 AppendAllText，
/// 没有任何裁剪 —— 19 班实测已经长到 1,842,830 字节 / 7,631 行，且待审期间每轮询还会
/// 各写一行（apply-skip-pending），只会越写越大，读取最近记录也要整份读进来。
///
/// 策略：超过上限就整体轮转到 <c>audit.log.1</c>（覆盖上一代），总量恒定不超过 2×上限，
/// 保留可回看的历史代际，与 <c>ConfigDiffBackup</c> 的保留上限同类做法。
///
/// 重要前提：audit.log <b>不在</b>同步指纹白名单（<c>RemoteLocalSnapshot.FileNames</c> 只有
/// 七个插件配置文件）里，也不在本地备份集合（AllLocalPaths）里，所以轮转它不会让本机判脏、
/// 不会触发上传 —— 裁剪自身绝不能变成新的抖动源。
/// </summary>
public static class AuditLogCapacity
{
    /// <summary>单代审计日志的字节上限（约 512 KiB，按实测行长约 240 字节估算 ≈ 2,200 行）。</summary>
    public const long MaxBytes = 512 * 1024;

    /// <summary>保留的历史代际数（.1），0 表示只保留当前文件。</summary>
    public const int KeepGenerations = 1;

    /// <summary>
    /// 追加前调用：当前文件超过上限就轮转到 <c>audit.log.1</c>。
    /// 任何异常都吞掉——审计日志的容量问题绝不能影响同步或命令主流程。
    /// </summary>
    public static void TrimIfNeeded(string path, long maxBytes = MaxBytes)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || maxBytes <= 0) return;
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length < maxBytes) return;
            Rotate(path, KeepGenerations);
        }
        catch
        {
            // 轮转失败（被占用、权限）就继续追加，下一轮再试。
        }
    }

    /// <summary>把 path 移到 path.1，先把最老的代际挤掉、中间代际依次后移（keep=0 时直接清空当前文件）。</summary>
    private static void Rotate(string path, int keep)
    {
        if (keep <= 0)
        {
            File.Delete(path);
            return;
        }
        var oldest = $"{path}.{keep}";
        if (File.Exists(oldest)) File.Delete(oldest);
        for (var i = keep - 1; i >= 1; i--)
        {
            var from = $"{path}.{i}";
            if (File.Exists(from)) File.Move(from, $"{path}.{i + 1}");
        }
        File.Move(path, $"{path}.1");
    }
}
