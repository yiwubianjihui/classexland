using System.Diagnostics;

namespace ClassExland.Infra;

/// <summary>设置页共用的文件/目录打开逻辑。</summary>
internal static class SettingsFileLauncher
{
    public static void OpenDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
            return;
        }

        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }

    public static void OpenFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("文件不存在。", path);
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }
}
