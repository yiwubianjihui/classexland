using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ClassExland.Features.Remote;
using Xunit;

namespace ClassExland.Tests;

public class RemoteEndpointTests
{
    [Fact]
    public void Sanitize_备用地址只保留合法HTTPS并去重限流()
    {
        var cfg = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://primary.example/",
            ActiveServerUrl = "https://47.238.193.61/",
            BackupServerUrls = new()
            {
                " https://backup.example/ ",
                "https://backup.example",
                "http://insecure.example",
                "not-a-url",
                "",
                "https://primary.example/",
                "https://47.238.193.61"
            }
        });

        Assert.Equal("https://primary.example", cfg.ServerUrl);
        Assert.Equal("https://47.238.193.61", cfg.ActiveServerUrl);
        Assert.Equal(new[] { "https://backup.example" }, cfg.BackupServerUrls);
    }

    [Fact]
    public void GetServerUrls_按主地址然后备用地址顺序去重()
    {
        var cfg = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://primary.example",
            ActiveServerUrl = "https://47.238.193.61",
            BackupServerUrls = new() { "https://backup-a.example", "https://primary.example", "https://47.238.193.61", "https://backup-b.example" }
        });

        Assert.Equal(
            new[] { "https://47.238.193.61", "https://primary.example", "https://backup-a.example", "https://backup-b.example" },
            RemoteEndpoints.GetServerUrls(cfg));
    }

    [Fact]
    public void BuildUrls_覆盖清单设备上传与指令且正确拼接查询()
    {
        var cfg = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://primary.example",
            ManifestPath = "/remote/manifest.php?channel=stable",
            UploadPath = "/remote/upload.php",
            DeviceName = "初一 2班"
        });

        Assert.Equal(
            "https://primary.example/remote/manifest.php?channel=stable&device=%E5%88%9D%E4%B8%80%202%E7%8F%AD",
            RemoteEndpoints.BuildManifestUrl(cfg, cfg.ServerUrl));
        Assert.Equal(
            "https://backup.example/remote/manifest.php?channel=stable&list=1&device=%E5%88%9D%E4%B8%80%202%E7%8F%AD",
            RemoteEndpoints.BuildManifestUrl(cfg, "https://backup.example", listDevices: true));
        Assert.Equal(
            "https://backup.example/remote/upload.php?device=%E5%88%9D%E4%B8%80%202%E7%8F%AD",
            RemoteEndpoints.BuildUploadUrl(cfg, "https://backup.example"));
        Assert.Equal(
            "https://backup.example/remote/command.php?device=%E5%88%9D%E4%B8%80%202%E7%8F%AD",
            RemoteEndpoints.BuildCommandUrl(cfg, "https://backup.example"));
    }

    [Fact]
    public void GetFallbackHost_IP备用地址复用主域名Host()
    {
        Assert.Equal(
            "classisland.yibianhui.cn",
            RemoteEndpoints.GetFallbackHost("https://47.238.193.61", "https://classisland.yibianhui.cn"));
        Assert.Equal(
            "classisland.yibianhui.cn:8443",
            RemoteEndpoints.GetFallbackHost("https://47.238.193.61:9443", "https://classisland.yibianhui.cn:8443"));
        Assert.Null(RemoteEndpoints.GetFallbackHost("https://backup.example", "https://primary.example"));
        Assert.Null(RemoteEndpoints.GetFallbackHost("https://47.238.193.61", "https://127.0.0.1"));
    }

    [Fact]
    public void CertificatePolicy_允许IP主机名不匹配但证书必须覆盖配置域名()
    {
        using var cert = CreateCertificate("classisland.example.com");

        Assert.True(RemoteCertificatePolicy.Validate(
            cert, null, SslPolicyErrors.RemoteCertificateNameMismatch,
            "classisland.example.com", "47.238.193.61"));
        Assert.False(RemoteCertificatePolicy.Validate(
            cert, null, SslPolicyErrors.RemoteCertificateNameMismatch,
            "47.238.193.61", "47.238.193.61"));
        Assert.False(RemoteCertificatePolicy.Validate(
            cert, null, SslPolicyErrors.RemoteCertificateNameMismatch,
            "other.example.com", "47.238.193.61"));
        Assert.False(RemoteCertificatePolicy.Validate(
            cert, null, SslPolicyErrors.RemoteCertificateNameMismatch,
            "classisland.example.com", "backup.example.com"));
        Assert.False(RemoteCertificatePolicy.Validate(
            cert, null, SslPolicyErrors.RemoteCertificateNameMismatch,
            "classisland.example.com", "classisland.example.com"));
    }

    [Fact]
    public void CertificatePolicy_证书链错误不能靠主机名匹配放行()
    {
        using var cert = CreateCertificate("classisland.example.com");

        Assert.False(RemoteCertificatePolicy.Validate(
            cert, null,
            SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors,
            "classisland.example.com", "47.238.193.61"));
    }

    [Fact]
    public void CertificatePolicy_无策略错误时仍要求证书存在()
    {
        using var cert = CreateCertificate("classisland.example.com");

        Assert.True(RemoteCertificatePolicy.Validate(cert, null, SslPolicyErrors.None, "", ""));
        Assert.False(RemoteCertificatePolicy.Validate(null, null, SslPolicyErrors.None, "", ""));
    }

    [Fact]
    public void ConnectionKey_地址代理超时任一变化都需重建客户端()
    {
        var baseCfg = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://classisland.example",
            ActiveServerUrl = "https://154.201.66.241",
            FetchTimeoutSeconds = 15
        });
        var same = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://classisland.example/",
            ActiveServerUrl = "https://154.201.66.241/",
            FetchTimeoutSeconds = 15
        });
        Assert.Equal(RemoteEndpoints.ConnectionKey(baseCfg), RemoteEndpoints.ConnectionKey(same));

        var changedTimeout = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://classisland.example",
            ActiveServerUrl = "https://154.201.66.241",
            FetchTimeoutSeconds = 30
        });
        Assert.NotEqual(RemoteEndpoints.ConnectionKey(baseCfg), RemoteEndpoints.ConnectionKey(changedTimeout));

        var changedActive = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://classisland.example",
            ActiveServerUrl = "https://47.238.193.61",
            FetchTimeoutSeconds = 15
        });
        Assert.NotEqual(RemoteEndpoints.ConnectionKey(baseCfg), RemoteEndpoints.ConnectionKey(changedActive));

        var proxied = RemoteConfig.Sanitize(new RemoteConfig
        {
            ServerUrl = "https://classisland.example",
            ActiveServerUrl = "https://154.201.66.241",
            FetchTimeoutSeconds = 15,
            ProxyMode = "url",
            ProxyUrl = "http://127.0.0.1:7890"
        });
        Assert.NotEqual(RemoteEndpoints.ConnectionKey(baseCfg), RemoteEndpoints.ConnectionKey(proxied));
    }

    private static X509Certificate2 CreateCertificate(string dnsName)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={dnsName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(dnsName);
        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }
}
