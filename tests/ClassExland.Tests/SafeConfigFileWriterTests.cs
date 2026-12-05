using System.Text.Json;
using ClassExland.Infra;
using Xunit;

namespace ClassExland.Tests;

public sealed class SafeConfigFileWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "classexland-config-writer-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void WriteAllText_创建缺失目录并写入内容()
    {
        var path = Path.Combine(_root, "nested", "Settings.json");

        SafeConfigFileWriter.WriteAllText(path, "{\"value\":1}");

        Assert.Equal("{\"value\":1}", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void WriteAllText_替换现有文件且不残留临时文件()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "Settings.json");
        File.WriteAllText(path, "old");

        SafeConfigFileWriter.WriteAllText(path, "新内容");

        Assert.Equal("新内容", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task WriteAllText_文件被短暂占用时重试并完成()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "Settings.json");
        File.WriteAllText(path, "old");

        Task write;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            write = Task.Run(() => SafeConfigFileWriter.WriteAllText(path, "new"));
            await Task.Delay(75);
            Assert.False(write.IsCompleted);
        }

        await write.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void WriteAllText_并发写入串行化且最终文件完整()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "Settings.json");

        Parallel.For(0, 40, i =>
            SafeConfigFileWriter.WriteAllText(path, $"{{\"value\":{i}}}"));

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.InRange(document.RootElement.GetProperty("value").GetInt32(), 0, 39);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
