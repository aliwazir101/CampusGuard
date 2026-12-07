namespace CampusGuard.Web.Configuration;

/// <summary>
/// OPS-2e (Phase A 2.3, D11-D16): the <c>Https</c> section of web.json. Off by default:
/// the dashboard then listens where <c>Urls</c> says, and Production accepts only a
/// loopback address there. With <see cref="Enabled"/> the Web sets its own listeners
/// and ignores <c>Urls</c>: HTTPS on <see cref="BindAddress"/>:<see cref="Port"/> with
/// the store certificate, plus plain HTTP on 127.0.0.1:<see cref="LoopbackHttpPort"/>
/// for the Worker's /eventHub and the /healthz probe only (everything else there is
/// redirected to <c>https://HostName:Port</c>). There is no LAN HTTP listener.
/// </summary>
public sealed class HttpsSettings
{
    public const string SectionName = "Https";

    /// <summary>Turns HTTPS mode on.</summary>
    public bool Enabled { get; set; }

    /// <summary>The name (or IP address) operators type; redirects always use it, never the request's Host.</summary>
    public string HostName { get; set; } = string.Empty;

    /// <summary>The LAN address the HTTPS listener binds to (an IP address; 0.0.0.0 = every IPv4 address).</summary>
    public string BindAddress { get; set; } = string.Empty;

    /// <summary>HTTPS port (D11: 5194 on the pilot PC, where 443 is taken).</summary>
    public int Port { get; set; } = 5194;

    /// <summary>Plain HTTP on 127.0.0.1 only, for the Worker's hub and /healthz (D11: 5193).</summary>
    public int LoopbackHttpPort { get; set; } = 5193;

    /// <summary>SHA-1 thumbprint of the certificate (New-CampusGuardCertificate.ps1 prints it).</summary>
    public string CertificateThumbprint { get; set; } = string.Empty;

    public string CertificateStoreLocation { get; set; } = "LocalMachine";

    public string CertificateStoreName { get; set; } = "My";

    /// <summary>D12: HSTS max-age, sent in HTTPS mode only (no includeSubDomains, no preload).</summary>
    public int HstsMaxAgeDays { get; set; } = 30;
}
