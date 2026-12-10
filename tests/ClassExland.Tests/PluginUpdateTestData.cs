using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClassExland.Features.Remote;
using ClassExland.Features.Update;
using ClassExland.Updater;
using Xunit;

namespace ClassExland.Tests;

internal sealed class PluginUpdateTestData
{
    public const string Secret = "test-update-secret";
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "ClassExlandTests", Guid.NewGuid().ToString("N"));
    public string PluginDirectory => Path.Combine(Root, "plugins", "ClassExland");
    public string StagingRoot => Path.Combine(Root, "plugins", ".class-exland-staging", "yibianhui.classexland");
    public string CacheDirectory => Path.Combine(Root, "config", "Cache");
    public string StatePath => Path.Combine(Root, "config", "plugin-update-state.json");
    public string BackupDirectory => Path.Combine(Root, "plugins", ".class-exland-backups", "plugin-update");
    public string RuntimeDirectory => Path.Combine(Root, "runtime");
    public FakeUpdateTransport Transport { get; } = new();
    public FixedClock Clock { get; } = new();
    public FakeUpdateEnvironment Environment { get; }
    public FakeUpdateLauncher Launcher { get; } = new();

    public PluginUpdateTestData()
    {
        Directory.CreateDirectory(PluginDirectory);
        Directory.CreateDirectory(CacheDirectory);
        File.WriteAllText(Path.Combine(PluginDirectory, "old.txt"), "old");
        Environment = new FakeUpdateEnvironment(this);
        Transport.CheckContent = SignedManifest("1.0.0.22");
        Transport.CheckSignature = Signature(Transport.CheckContent);
    }

    public byte[] BuildPackage(string version = "1.0.0.22", string? pluginId = UpdateProtocol.DefaultPluginId,
        string apiVersion = UpdateProtocol.ExpectedApiVersion, string? extraEntry = null, string? extraContent = null)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            Add(archive, "manifest.yml", $"id: {pluginId}\nversion: {version}\napiVersion: {apiVersion}\nentranceAssembly: ClassExland.dll\n");
            using (var source = File.OpenRead(typeof(ClassExland.Features.Remote.RemoteConfig).Assembly.Location))
            using (var target = archive.CreateEntry("ClassExland.dll").Open())
                source.CopyTo(target);
            if (extraEntry is not null)
            {
                using var extra = archive.CreateEntry(extraEntry).Open();
                var bytes = Encoding.UTF8.GetBytes(extraContent ?? "extra");
                extra.Write(bytes);
            }
        }
        return stream.ToArray();
    }

    public void SetPackage(byte[] package)
    {
        Transport.PackageContent = package;
        var manifest = JsonSerializer.Deserialize<PluginUpdateManifest>(Transport.CheckContent)!;
        manifest.Size = package.Length;
        manifest.Sha256 = Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant();
        Transport.CheckContent = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest));
        Transport.CheckSignature = Signature(Transport.CheckContent);
    }

    public static byte[] SignedManifest(string latestVersion, bool available = true, string minSupported = "1.0.0.21")
        => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            ok = true, pluginId = UpdateProtocol.DefaultPluginId, channel = "stable", device = "test",
            currentVersion = "1.0.0.21", latestVersion, minSupportedVersion = minSupported,
            updateAvailable = available, downloadPath = "/remote/downloads/test.cipx", downloadUrl = "https://remote.example/remote/downloads/test.cipx",
            sha256 = new string('a', 64), size = 100, releaseUrl = "", publishedAt = "", cohort = "enrolled", message = "found"
        }));

    public static string Signature(byte[] content) => Convert.ToHexString(UpdateProtocol.ComputeHmac(content, Secret));

    public PluginUpdateService CreateService(IPluginUpdateNotifications? notifications = null)
    {
        var paths = new TestPaths(this);
        var store = new RemoteConfigStore(paths);
        store.Save(new RemoteConfig
        {
            Enabled = true, ServerUrl = "https://remote.example", ActiveServerUrl = "https://47.1.1.1",
            DeviceName = "test", BearerToken = "token", HmacSecret = Secret
        });
        return new PluginUpdateService(store, paths, Environment, Clock, Transport, Launcher, notifications);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
    }

    private static void Add(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(text);
    }

    private sealed class TestPaths : ClassExland.Contracts.IPluginPaths
    {
        private readonly PluginUpdateTestData _data;
        public TestPaths(PluginUpdateTestData data) { _data = data; Directory.CreateDirectory(ConfigDirectory); }
        public string ConfigDirectory => Path.Combine(_data.Root, "config");
        public string BackupDirectory => Path.Combine(ConfigDirectory, "Backups");
        public string AuditLogPath => Path.Combine(ConfigDirectory, "audit.log");
        public string CacheDirectory => _data.CacheDirectory;
        public string Get(string name) => Path.Combine(ConfigDirectory, name);
    }
}

internal sealed class FakeUpdateTransport : IPluginUpdateTransport
{
    public byte[] CheckContent { get; set; } = Array.Empty<byte>();
    public string? CheckSignature { get; set; }
    public byte[] PackageContent { get; set; } = Array.Empty<byte>();
    public List<string> Urls { get; } = new();
    public List<bool> DownloadHadBearer { get; } = new();

    public Task<HttpResponseMessage> SendAsync(Func<string, HttpRequestMessage> factory, CancellationToken ct)
    {
        var request = factory("https://47.1.1.1");
        Urls.Add(request.RequestUri!.ToString());
        var isCheck = request.RequestUri.AbsolutePath.EndsWith("update.php");
        if (!isCheck) DownloadHadBearer.Add(request.Headers.Authorization is not null);
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(isCheck ? CheckContent : PackageContent),
            RequestMessage = request
        };
        if (isCheck && CheckSignature is not null) response.Headers.TryAddWithoutValidation("X-ClassExland-Signature", CheckSignature);
        return Task.FromResult(response);
    }
}

internal sealed class FakeUpdateEnvironment : IPluginUpdateEnvironment
{
    private readonly PluginUpdateTestData _data;
    public FakeUpdateEnvironment(PluginUpdateTestData data) => _data = data;
    public UpdateScheduleSnapshot Current { get; set; } = new(UpdateTimeState.Breaking, DateTimeOffset.UtcNow, null);
    public int StopCalls { get; private set; }
    public Action? OnStop { get; set; }
    public UpdateScheduleSnapshot Snapshot() => Current;
    public PluginUpdateInstallation GetInstallation() => new(_data.PluginDirectory, "1.0.0.21", UpdateProtocol.DefaultPluginId,
        UpdateProtocol.ExpectedApiVersion, "ClassExland.dll");
    public string GetStatePath() => _data.StatePath;
    public string GetStagingDirectory() => _data.StagingRoot;
    public string GetBackupDirectory() => _data.BackupDirectory;
    public string GetUpdaterRuntimeDirectory() => _data.RuntimeDirectory;
    public string GetHostExecutable() => Environment.ProcessPath!;
    public bool HostUsesDotnet => false;
    public IReadOnlyList<string> GetHostArguments() => new[] { "--test", "value with space" };
    public string GetHostWorkingDirectory() => Path.GetTempPath();
    public int HostProcessId => 1234;
    public void StopHost() { StopCalls++; OnStop?.Invoke(); }
}

internal sealed class FakeUpdateLauncher : IPluginUpdateProcessLauncher
{
    public List<UpdaterRequest> Requests { get; } = new();
    public int Start(UpdaterRequest request, string runtimeDirectory)
    {
        Requests.Add(request);
        Assert.True(File.Exists(Path.Combine(runtimeDirectory, "ClassExland.Updater.dll")));
        return 4321;
    }
}

internal sealed class FakeUpdateNotifications : IPluginUpdateNotifications
{
    public List<string> Versions { get; } = new();
    public Task NotifySucceededAsync(string version, CancellationToken ct) { Versions.Add(version); return Task.CompletedTask; }
}

internal sealed class FixedClock : IPluginUpdateClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
}

internal sealed class FakeRestartProbe : IHostRestartProbe
{
    public bool Healthy { get; set; } = true;
    public bool WaitHealthy(Process process) => Healthy;
}
