using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace ClassExland.Features.Remote;

public static class RemoteCertificatePolicy
{
    public static bool Validate(
        X509Certificate2? certificate,
        X509Chain? chain,
        SslPolicyErrors policyErrors,
        string? expectedHost,
        string? requestHost)
    {
        if (certificate is null) return false;
        if (policyErrors == SslPolicyErrors.None) return true;

        // 仅 IP 直连允许主机名不匹配；仍要求证书链有效，且证书覆盖主服务器域名。
        if ((policyErrors & ~SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return false;
        if (!IsIpAddress(requestHost) || IsIpAddress(expectedHost)) return false;
        if (string.IsNullOrWhiteSpace(expectedHost)) return false;
        try
        {
            return certificate.MatchesHostname(expectedHost, allowWildcards: true, allowCommonName: false);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsIpAddress(string? host)
        => IPAddress.TryParse((host ?? "").Trim('[', ']'), out _);
}
