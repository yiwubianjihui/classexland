namespace ClassExland.Infra;

public static class SafeConfigFileWriter
{
    private static readonly object SyncRoot = new();

    public static void WriteAllText(string path, string content)
    {
        lock (SyncRoot)
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath)!;
            var temporaryPath = Path.Combine(
                directory,
                $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

            Directory.CreateDirectory(directory);
            try
            {
                using (var stream = new FileStream(
                           temporaryPath,
                           FileMode.CreateNew,
                           FileAccess.Write,
                           FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(content);
                    stream.Flush(true);
                }

                // 先写临时文件再替换，避免宿主读到写了一半的 JSON；文件被占用时短暂重试。
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        File.Move(temporaryPath, fullPath, true);
                        return;
                    }
                    catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 29)
                    {
                        Thread.Sleep(10);
                    }
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }
    }
}
