using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ClassExland.Updater;
using Xunit;

namespace ClassExland.Tests;

public class PluginUpdateProtocolTests
{
    [Theory]
    [InlineData("1.0.0.22", "1.0.0.21", true)]
    [InlineData("1.0.0.21", "1.0.0.21", false)]
    [InlineData("1.0.0.20", "1.0.0.21", true)]
    [InlineData("1.0.0.21-rc.1", "1.0.0.21", true)]
    public void Manifest_版本升级同版降级和预发布边界(string latest, string minimum, bool available)
    {
        var data = new PluginUpdateTestData();
        try
        {
            var content = PluginUpdateTestData.SignedManifest(latest, available, minimum);
            var result = UpdateProtocol.ParseManifest(content, PluginUpdateTestData.Signature(content), PluginUpdateTestData.Secret, "1.0.0.21");
            Assert.Equal(available, result.UpdateAvailable);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public void Manifest_缺少或错误HMAC一律拒绝()
    {
        var content = PluginUpdateTestData.SignedManifest("1.0.0.22");
        Assert.False(UpdateProtocol.VerifyHmac(content, null, PluginUpdateTestData.Secret));
        Assert.False(UpdateProtocol.VerifyHmac(content, "00", PluginUpdateTestData.Secret));
        Assert.False(UpdateProtocol.VerifyHmac(content, PluginUpdateTestData.Signature(content), ""));
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.ParseManifest(content, new string('0', 64), PluginUpdateTestData.Secret, "1.0.0.21"));
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.ParseManifest(content, PluginUpdateTestData.Signature(content), "", "1.0.0.21"));
    }

    [Fact]
    public void Manifest_错误插件ID不支持版本和矛盾状态拒绝()
    {
        var content = PluginUpdateTestData.SignedManifest("1.0.0.22");
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.ParseManifest(content, PluginUpdateTestData.Signature(content), PluginUpdateTestData.Secret, "1.0.0.21", "other.plugin"));
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.ParseManifest(content, PluginUpdateTestData.Signature(content), PluginUpdateTestData.Secret, "1.0.0.20"));
        var contradictory = PluginUpdateTestData.SignedManifest("1.0.0.21", true);
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.ParseManifest(contradictory, PluginUpdateTestData.Signature(contradictory), PluginUpdateTestData.Secret, "1.0.0.21"));
    }

    [Theory]
    [InlineData("../escape.dll")]
    [InlineData("/absolute.dll")]
    [InlineData("folder/../../escape.dll")]
    [InlineData("C:/windows/system32/bad.dll")]
    [InlineData("folder/file.dll:stream")]
    public void Package_路径穿越和ADS拒绝(string entry)
    {
        var data = new PluginUpdateTestData();
        try
        {
            var package = data.BuildPackage(extraEntry: entry);
            Assert.Throws<InvalidDataException>(() => UpdateProtocol.ExtractPackage(WritePackage(package), Hash(package),
                UpdateProtocol.DefaultPluginId, UpdateProtocol.ExpectedApiVersion, Path.Combine(data.Root, "stage")));
        }
        finally { data.Dispose(); }
    }

    [Theory]
    [InlineData("wrong.plugin", "2.0.0.0")]
    [InlineData("yibianhui.classexland", "3.0.0.0")]
    public void Package_错误ID或API版本拒绝(string pluginId, string apiVersion)
    {
        var data = new PluginUpdateTestData();
        try
        {
            var package = data.BuildPackage(pluginId: pluginId, apiVersion: apiVersion);
            Assert.Throws<InvalidDataException>(() => UpdateProtocol.ExtractPackage(WritePackage(package), Hash(package),
                UpdateProtocol.DefaultPluginId, UpdateProtocol.ExpectedApiVersion, Path.Combine(data.Root, "stage")));
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public void Package_损坏哈希拒绝且合法包提取元数据()
    {
        var data = new PluginUpdateTestData();
        try
        {
            var package = data.BuildPackage();
            var path = WritePackage(package);
            Assert.Throws<InvalidDataException>(() => UpdateProtocol.ExtractPackage(path, new string('0', 64),
                UpdateProtocol.DefaultPluginId, UpdateProtocol.ExpectedApiVersion, Path.Combine(data.Root, "stage")));
            var metadata = UpdateProtocol.ExtractPackage(path, Hash(package), UpdateProtocol.DefaultPluginId,
                UpdateProtocol.ExpectedApiVersion, Path.Combine(data.Root, "stage"));
            Assert.Equal("ClassExland", metadata.AssemblyName);
            Assert.Equal("1.0.0.22", metadata.Version);
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public void Package_重复条目与错误入口AssemblyName拒绝()
    {
        var data = new PluginUpdateTestData();
        try
        {
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                archive.CreateEntry("ClassExland.dll");
                archive.CreateEntry("ClassExland.dll");
            }
            var bytes = stream.ToArray();
            Assert.Throws<InvalidDataException>(() => UpdateProtocol.ExtractPackage(WritePackage(bytes), Hash(bytes),
                UpdateProtocol.DefaultPluginId, UpdateProtocol.ExpectedApiVersion, Path.Combine(data.Root, "stage")));

            var wrongAssembly = data.BuildPackage();
            using var replacementStream = new MemoryStream();
            using (var replacement = new ZipArchive(replacementStream, ZipArchiveMode.Create, true))
            {
                using (var reader = new ZipArchive(new MemoryStream(wrongAssembly), ZipArchiveMode.Read))
                using (var writer = new StreamWriter(replacement.CreateEntry("manifest.yml").Open()))
                using (var manifestReader = new StreamReader(reader.GetEntry("manifest.yml")!.Open()))
                    writer.Write(manifestReader.ReadToEnd());
                using var source = File.OpenRead(typeof(PluginUpdateProtocolTests).Assembly.Location);
                using var target = replacement.CreateEntry("ClassExland.dll").Open();
                source.CopyTo(target);
            }
            var package = replacementStream.ToArray();
            Assert.Throws<InvalidDataException>(() => UpdateProtocol.ExtractPackage(WritePackage(package), Hash(package),
                UpdateProtocol.DefaultPluginId, UpdateProtocol.ExpectedApiVersion, Path.Combine(data.Root, "stage2")));
        }
        finally { data.Dispose(); }
    }

    [Fact]
    public void StagedUpdate_新增未登记文件被拒绝()
    {
        var data = new PluginUpdateTestData();
        try
        {
            var package = data.BuildPackage();
            var staging = Path.Combine(data.Root, "stage");
            var metadata = UpdateProtocol.ExtractPackage(WritePackage(package), Hash(package), UpdateProtocol.DefaultPluginId,
                UpdateProtocol.ExpectedApiVersion, staging);
            var staged = StagedUpdate.Create(WritePackage(package), Hash(package), staging, metadata);
            staged.Save(staging);
            staged.Verify(staging);
            File.WriteAllText(Path.Combine(staging, "injected.dll"), "bad");
            Assert.Throws<InvalidDataException>(() => staged.Verify(staging));
        }
        finally { data.Dispose(); }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string WritePackage(byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), "ClassExlandTests", Guid.NewGuid().ToString("N"), "package.cipx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }
}
