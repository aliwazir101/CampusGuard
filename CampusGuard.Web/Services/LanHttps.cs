using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CampusGuard.Web.Configuration;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HostFiltering;

namespace CampusGuard.Web.Services;

/// <summary>
/// OPS-2e (Phase A 2.3, D11-D16): the dashboard on the LAN over HTTPS.
/// <list type="bullet">
/// <item>Listeners (set in code, <c>Urls</c> ignored): HTTPS on BindAddress:Port with the
/// certificate found by thumbprint, and plain HTTP on 127.0.0.1:LoopbackHttpPort. No LAN
/// HTTP listener.</item>
/// <item>The loopback listener serves only /eventHub (the Worker) and /healthz (Start's
/// probe, the Worker's dashboard check); everything else gets a 308 to
/// <c>https://HostName:Port/path?query</c>, built from configuration, never from the
/// request's Host. /eventHub over HTTPS answers 404: the hub is loopback-only.</item>
/// <item>Cookie <c>__Host-CampusGuard.Auth</c> (Secure, HttpOnly, SameSite Lax), antiforgery
/// Secure, HSTS (max-age only), AllowedHosts = HostName, BindAddress, localhost, 127.0.0.1.</item>
/// <item>The certificate must have a usable private key, the Server Authentication EKU
/// and be valid now; under 30 days left, or a HostName / BindAddress missing from its
/// SAN, is a warning.</item>
/// </list>
/// Without HTTPS mode, Production refuses any non-loopback binding (<see cref="FindLanBinding"/>).
/// </summary>
public static class LanHttps
{
    public const string AuthCookieName = "__Host-CampusGuard.Auth";

    public const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

    public const string HealthPath = "/healthz";

    public static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(30);

    public static HttpsSettings Read(IConfiguration configuration) =>
        configuration.GetSection(HttpsSettings.SectionName).Get<HttpsSettings>() ?? new HttpsSettings();

    // ---- Settings ---------------------------------------------------------------

    /// <summary>Problems with an enabled <c>Https</c> section; empty when it can start.</summary>
    public static IReadOnlyList<string> Validate(HttpsSettings settings, IConfiguration configuration)
    {
        var problems = new List<string>();
        if (Uri.CheckHostName(settings.HostName?.Trim()) is UriHostNameType.Unknown or UriHostNameType.Basic)
            problems.Add($"Https:HostName must be a DNS name or an IP address (found '{settings.HostName}').");
        if (!IPAddress.TryParse(settings.BindAddress?.Trim(), out _))
            problems.Add($"Https:BindAddress must be an IP address of this PC, or 0.0.0.0 (found '{settings.BindAddress}').");
        if (settings.Port is < 1 or > 65535)
            problems.Add($"Https:Port must be 1..65535 (found {settings.Port}).");
        if (settings.LoopbackHttpPort is < 1 or > 65535)
            problems.Add($"Https:LoopbackHttpPort must be 1..65535 (found {settings.LoopbackHttpPort}).");
        else if (settings.LoopbackHttpPort == settings.Port)
            problems.Add("Https:LoopbackHttpPort must differ from Https:Port.");
        if (NormalizeThumbprint(settings.CertificateThumbprint) is null)
            problems.Add("Https:CertificateThumbprint must be the certificate's 40-character SHA-1 thumbprint.");
        if (!Enum.TryParse<StoreLocation>(settings.CertificateStoreLocation, ignoreCase: true, out _))
            problems.Add($"Https:CertificateStoreLocation must be LocalMachine or CurrentUser (found '{settings.CertificateStoreLocation}').");
        if (!Enum.TryParse<StoreName>(settings.CertificateStoreName, ignoreCase: true, out _))
            problems.Add($"Https:CertificateStoreName must be a certificate store name such as My (found '{settings.CertificateStoreName}').");
        if (settings.HstsMaxAgeDays is < 1 or > 365)
            problems.Add($"Https:HstsMaxAgeDays must be 1..365 (found {settings.HstsMaxAgeDays}).");
        if (configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
            problems.Add("Kestrel:Endpoints cannot be combined with Https:Enabled (the HTTPS mode sets every listener itself).");
        return problems;
    }

    /// <summary>Upper-case hex without spaces or invisible marks (copied from the certificate dialog); null when not 40 hex digits.</summary>
    public static string? NormalizeThumbprint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var hex = new string(value.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        bool onlyHexAndSpacing = value.All(c => Uri.IsHexDigit(c) || char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format || c == ':');
        return onlyHexAndSpacing && hex.Length == 40 ? hex : null;
    }

    /// <summary>
    /// The first binding (Urls, ASPNETCORE_URLS, --urls, HTTP_PORTS / HTTPS_PORTS, Kestrel:Endpoints)
    /// that is not a loopback address; null when the dashboard listens on this PC only.
    /// </summary>
    public static string? FindLanBinding(IConfiguration configuration)
    {
        foreach (string url in (configuration["urls"] ?? string.Empty)
                     .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!IsLoopbackUrl(url))
                return url;
        }

        foreach (string key in new[] { "http_ports", "https_ports" })
        {
            string? ports = configuration[key];
            if (!string.IsNullOrWhiteSpace(ports))
                return $"{key.ToUpperInvariant()}={ports} (every address)";
        }

        foreach (var endpoint in configuration.GetSection("Kestrel:Endpoints").GetChildren())
        {
            string? url = endpoint["Url"];
            if (url is null || !IsLoopbackUrl(url))
                return $"Kestrel:Endpoints:{endpoint.Key} ({url ?? "no Url"})";
        }

        return null;
    }

    /// <summary>True for localhost, 127.x and ::1 (the forms Kestrel accepts in a URL).</summary>
    public static bool IsLoopbackUrl(string url)
    {
        int scheme = url.IndexOf("://", StringComparison.Ordinal);
        string rest = scheme >= 0 ? url[(scheme + 3)..] : url;
        int slash = rest.IndexOf('/');
        string authority = slash >= 0 ? rest[..slash] : rest;
        string host;
        if (authority.StartsWith('['))
        {
            int close = authority.IndexOf(']');
            host = close > 0 ? authority[1..close] : authority;
        }
        else
        {
            int colon = authority.LastIndexOf(':');
            host = colon >= 0 ? authority[..colon] : authority;
        }

        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
               (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
    }

    // ---- Certificate --------------------------------------------------------------

    /// <summary>The certificate named by the settings, or null with the reason.</summary>
    public static X509Certificate2? FindCertificate(HttpsSettings settings, out string? error)
    {
        string thumbprint = NormalizeThumbprint(settings.CertificateThumbprint)!;
        var location = Enum.Parse<StoreLocation>(settings.CertificateStoreLocation, ignoreCase: true);
        var name = Enum.Parse<StoreName>(settings.CertificateStoreName, ignoreCase: true);
        try
        {
            using var store = new X509Store(name, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
            if (found.Count == 0)
            {
                error = $"Refusing to start: certificate {thumbprint} (Https:CertificateThumbprint) not found in {location}\\{name}.";
                return null;
            }

            for (int i = 1; i < found.Count; i++)
                found[i].Dispose();
            error = null;
            return found[0];
        }
        catch (CryptographicException ex)
        {
            error = $"Refusing to start: the certificate store {location}\\{name} cannot be opened ({ex.GetType().Name}).";
            return null;
        }
    }

    /// <summary>Errors refuse the start; warnings are logged (and the expiry shows on the Admin banner).</summary>
    public static CertificateCheck Check(X509Certificate2 certificate, HttpsSettings settings, DateTimeOffset now)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        string subject = $"certificate {certificate.Thumbprint} ({certificate.Subject})";

        if (!certificate.HasPrivateKey)
        {
            errors.Add($"The {subject} has no private key in the store.");
        }
        else
        {
            string? keyProblem = ProbePrivateKey(certificate);
            if (keyProblem is not null)
                errors.Add($"The private key of the {subject} {keyProblem}");
        }

        var eku = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        if (eku is null || !eku.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == ServerAuthenticationOid))
            errors.Add($"The {subject} lacks the Server Authentication purpose (EKU {ServerAuthenticationOid}).");

        DateTimeOffset notBefore = new(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        DateTimeOffset notAfter = new(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        if (now < notBefore)
            errors.Add($"The {subject} is not valid before {notBefore:yyyy-MM-dd HH:mm} UTC.");
        else if (now > notAfter)
            errors.Add($"The {subject} expired on {notAfter:yyyy-MM-dd} UTC. Renew it (docs/DEPLOYMENT.md, HTTPS).");
        else if (notAfter - now < ExpiryWarning)
            warnings.Add($"The {subject} expires on {notAfter:yyyy-MM-dd} UTC ({Math.Max(0, (int)(notAfter - now).TotalDays)} days left). Renew it (docs/DEPLOYMENT.md, HTTPS).");

        var san = SubjectAlternativeName(certificate);
        if (san is null)
        {
            warnings.Add($"The {subject} has no Subject Alternative Name: browsers will reject it for {settings.HostName}.");
        }
        else
        {
            if (!SanCovers(san, settings.HostName))
                warnings.Add($"Https:HostName {settings.HostName} is not in the SAN of the {subject}: browsers will reject it.");
            if (IPAddress.TryParse(settings.BindAddress, out var bind) &&
                !bind.Equals(IPAddress.Any) && !bind.Equals(IPAddress.IPv6Any) &&
                !san.EnumerateIPAddresses().Any(bind.Equals))
            {
                warnings.Add($"Https:BindAddress {bind} is not in the SAN of the {subject}: only https://{settings.HostName} will be trusted.");
            }
        }

        return new CertificateCheck(errors, warnings);
    }

    private static string? ProbePrivateKey(X509Certificate2 certificate)
    {
        byte[] probe = "CampusGuard HTTPS key check"u8.ToArray();
        try
        {
            using (RSA? rsa = certificate.GetRSAPrivateKey())
            {
                if (rsa is not null)
                {
                    rsa.SignData(probe, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    return null;
                }
            }

            using (ECDsa? ecdsa = certificate.GetECDsaPrivateKey())
            {
                if (ecdsa is not null)
                {
                    ecdsa.SignData(probe, HashAlgorithmName.SHA256);
                    return null;
                }
            }

            return "is neither RSA nor ECDSA.";
        }
        catch (CryptographicException ex)
        {
            return $"cannot be used by this account ({Environment.UserDomainName}\\{Environment.UserName}, {ex.GetType().Name}). " +
                   "Grant it Read with deploy\\Set-CampusGuardCertificate.ps1.";
        }
    }

    private static X509SubjectAlternativeNameExtension? SubjectAlternativeName(X509Certificate2 certificate)
    {
        var extension = certificate.Extensions.Cast<X509Extension>().FirstOrDefault(e => e.Oid?.Value == "2.5.29.17");
        return extension is null ? null : new X509SubjectAlternativeNameExtension(extension.RawData, extension.Critical);
    }

    private static bool SanCovers(X509SubjectAlternativeNameExtension san, string hostName)
    {
        if (IPAddress.TryParse(hostName, out var ip))
            return san.EnumerateIPAddresses().Any(ip.Equals);

        foreach (string dns in san.EnumerateDnsNames())
        {
            if (string.Equals(dns, hostName, StringComparison.OrdinalIgnoreCase))
                return true;
            // A wildcard covers exactly one left-most label.
            if (dns.StartsWith("*.", StringComparison.Ordinal))
            {
                int dot = hostName.IndexOf('.');
                if (dot > 0 && string.Equals(dns[1..], hostName[dot..], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    // ---- Hosting ------------------------------------------------------------------

    /// <summary>Listeners, HSTS, allowed hosts and Secure cookies for HTTPS mode (call before Build).</summary>
    public static void Apply(WebApplicationBuilder builder, HttpsSettings settings, X509Certificate2 certificate)
    {
        // Urls (and ASPNETCORE_URLS / HTTP_PORTS) are ignored: the listeners below are the only
        // ones. The host still falls back to the Urls it read at startup, and Kestrel then
        // logs "Overriding address(es)" and keeps the endpoints below, unless
        // preferHostingUrls is true: forced false here, so Urls can never win.
        builder.WebHost.UseSetting(WebHostDefaults.ServerUrlsKey, string.Empty);
        builder.WebHost.UseSetting(WebHostDefaults.HttpPortsKey, string.Empty);
        builder.WebHost.UseSetting(WebHostDefaults.HttpsPortsKey, string.Empty);
        builder.WebHost.UseSetting(WebHostDefaults.PreferHostingUrlsKey, "false");

        var bind = IPAddress.Parse(settings.BindAddress.Trim());
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(bind, settings.Port, listen => listen.UseHttps(certificate));
            kestrel.Listen(IPAddress.Loopback, settings.LoopbackHttpPort);
        });

        builder.Services.AddHsts(options =>
        {
            options.MaxAge = TimeSpan.FromDays(settings.HstsMaxAgeDays);
            options.IncludeSubDomains = false;
            options.Preload = false;
        });
        // Configure runs before the framework's PostConfigure, which then keeps this list.
        builder.Services.Configure<HostFilteringOptions>(options => options.AllowedHosts = AllowedHosts(settings).ToList());
        builder.Services.AddAntiforgery(options => options.Cookie.SecurePolicy = CookieSecurePolicy.Always);
        builder.Services.PostConfigure<CookieAuthenticationOptions>(
            CookieAuthenticationDefaults.AuthenticationScheme, ConfigureAuthCookie);
    }

    /// <summary>D13: the sign-in cookie in HTTPS mode (a <c>__Host-</c> cookie: Secure, Path=/, no Domain).</summary>
    public static void ConfigureAuthCookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = AuthCookieName;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.Path = "/";
        options.Cookie.Domain = null;
    }

    public static IReadOnlyList<string> AllowedHosts(HttpsSettings settings)
    {
        var hosts = new List<string> { HostForUrl(settings.HostName.Trim()) };
        if (IPAddress.TryParse(settings.BindAddress?.Trim(), out var bind) &&
            !bind.Equals(IPAddress.Any) && !bind.Equals(IPAddress.IPv6Any))
        {
            hosts.Add(HostForUrl(bind.ToString()));
        }

        hosts.Add("localhost");
        hosts.Add("127.0.0.1");
        return hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The HTTPS address for a request that reached the loopback listener; never uses the request's Host.</summary>
    public static string RedirectLocation(HttpsSettings settings, PathString pathBase, PathString path, QueryString query)
    {
        string port = settings.Port == 443 ? string.Empty : ":" + settings.Port.ToString(CultureInfo.InvariantCulture);
        string target = pathBase.Add(path).ToUriComponent();
        if (target.Length == 0)
            target = "/";
        return "https://" + HostForUrl(settings.HostName.Trim()) + port + target + query.ToUriComponent();
    }

    /// <summary>The dashboard's HTTPS address (for the log and the runbook).</summary>
    public static string PublicUrl(HttpsSettings settings) => RedirectLocation(settings, PathString.Empty, PathString.Empty, QueryString.Empty);

    /// <summary>
    /// First in the pipeline in HTTPS mode. Plain HTTP can only arrive on the loopback
    /// listener: /eventHub and /healthz pass, anything else is redirected (308) to HTTPS.
    /// Over HTTPS, /eventHub is answered 404 (the hub is loopback-only).
    /// </summary>
    public static IApplicationBuilder UseLanHttpsListeners(this IApplicationBuilder app, HttpsSettings settings)
    {
        return app.Use(async (context, next) =>
        {
            var request = context.Request;
            bool hub = request.Path.StartsWithSegments(EventPublisher.HubPath, StringComparison.OrdinalIgnoreCase);
            if (!request.IsHttps)
            {
                if (hub || string.Equals(request.Path.Value, HealthPath, StringComparison.OrdinalIgnoreCase))
                {
                    await next(context);
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status308PermanentRedirect;
                context.Response.Headers.Location = RedirectLocation(settings, request.PathBase, request.Path, request.QueryString);
                return;
            }

            if (hub)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next(context);
        });
    }

    public static string Describe(HttpsSettings settings, X509Certificate2 certificate) =>
        $"HTTPS: {PublicUrl(settings)} on {settings.BindAddress}:{settings.Port}, certificate {certificate.Thumbprint} " +
        $"({certificate.Subject}, expires {certificate.NotAfter.ToUniversalTime():yyyy-MM-dd} UTC); " +
        $"loopback http://127.0.0.1:{settings.LoopbackHttpPort} serves /eventHub and /healthz only; Urls is ignored; " +
        $"HSTS max-age {settings.HstsMaxAgeDays} days.";

    private static string HostForUrl(string host) =>
        IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : host;
}

public sealed record CertificateCheck(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

/// <summary>What the running Web knows about its HTTPS certificate (the Admin banner warns before it expires).</summary>
public sealed class LanHttpsStatus
{
    public static readonly LanHttpsStatus Disabled = new(false, null, null, null);

    public LanHttpsStatus(bool enabled, string? publicUrl, string? thumbprint, DateTime? notAfterUtc)
    {
        Enabled = enabled;
        PublicUrl = publicUrl;
        Thumbprint = thumbprint;
        NotAfterUtc = notAfterUtc;
    }

    public bool Enabled { get; }

    public string? PublicUrl { get; }

    public string? Thumbprint { get; }

    public DateTime? NotAfterUtc { get; }

    public bool ExpiresSoon(DateTime nowUtc) =>
        Enabled && NotAfterUtc is { } end && end - nowUtc < LanHttps.ExpiryWarning;

    public int DaysLeft(DateTime nowUtc) =>
        NotAfterUtc is { } end ? Math.Max(0, (int)Math.Floor((end - nowUtc).TotalDays)) : 0;

    /// <summary>The banner line for Admins while the certificate has under 30 days left; null otherwise.</summary>
    public string? AdminWarning(DateTime nowUtc)
    {
        if (!ExpiresSoon(nowUtc) || NotAfterUtc is not { } end)
            return null;
        string date = DateTime.SpecifyKind(end, DateTimeKind.Utc).ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        // UI-PLAN P4: plain words for the screen; the thumbprint and the runbook stay in the log and the docs.
        return end <= nowUtc
            ? $"The HTTPS certificate ran out on {date}: browsers refuse the dashboard. Ask the administrator to renew it."
            : $"The HTTPS certificate runs out on {date} ({DaysLeft(nowUtc)} days). Ask the administrator to renew it.";
    }
}
