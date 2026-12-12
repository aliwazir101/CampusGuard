using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2 commit 5 (OPS-2e, D11-D16): the dashboard on the LAN over HTTPS. Settings
/// and certificate checks; a real Kestrel host with the HTTPS listener and the
/// loopback HTTP listener exactly as <see cref="LanHttps.Apply"/> sets them; the real
/// Web executable refusing plain HTTP beyond this PC and an unusable HTTPS section.
/// No certificate store is written: the Kestrel test uses an in-memory certificate.
/// </summary>
public sealed class Ops2HttpsTests
{
    private const string Host = "campusguard.test";

    // ---- Settings ------------------------------------------------------------

    [Fact]
    public void Validate_AWellFormedSection_HasNoProblems()
    {
        Assert.Empty(LanHttps.Validate(Settings(), EmptyConfiguration()));
        Assert.Empty(LanHttps.Validate(Settings(host: "192.0.2.10", bind: "0.0.0.0"), EmptyConfiguration()));
    }

    [Fact]
    public void Validate_ReportsEveryProblem()
    {
        var settings = new HttpsSettings
        {
            Enabled = true,
            HostName = "",
            BindAddress = "the-lan",
            Port = 0,
            LoopbackHttpPort = 70000,
            CertificateThumbprint = "abc",
            CertificateStoreLocation = "Elsewhere",
            CertificateStoreName = "NoSuchStore",
            HstsMaxAgeDays = 0
        };
        var configuration = Configuration(("Kestrel:Endpoints:Lan:Url", "http://0.0.0.0:80"));

        string problems = string.Join("\n", LanHttps.Validate(settings, configuration));

        foreach (string expected in new[]
                 {
                     "Https:HostName", "Https:BindAddress", "Https:Port", "Https:LoopbackHttpPort", "Https:CertificateThumbprint",
                     "Https:CertificateStoreLocation", "Https:CertificateStoreName", "Https:HstsMaxAgeDays", "Kestrel:Endpoints"
                 })
        {
            Assert.Contains(expected, problems);
        }

        var samePorts = Settings();
        samePorts.LoopbackHttpPort = samePorts.Port;
        Assert.Contains("Https:LoopbackHttpPort must differ from Https:Port.", LanHttps.Validate(samePorts, EmptyConfiguration()));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef01234567", "0123456789ABCDEF0123456789ABCDEF01234567")]
    [InlineData("01 23 45 67 89 ab cd ef 01 23 45 67 89 ab cd ef 01 23 45 67", "0123456789ABCDEF0123456789ABCDEF01234567")]
    [InlineData("‎0123456789abcdef0123456789abcdef01234567", "0123456789ABCDEF0123456789ABCDEF01234567")]
    [InlineData("01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67", "0123456789ABCDEF0123456789ABCDEF01234567")]
    [InlineData("0123456789abcdef0123456789abcdef0123456", null)]
    [InlineData("0123456789abcdef0123456789abcdef0123456g", null)]
    [InlineData("", null)]
    public void NormalizeThumbprint_AcceptsCopiedFormsOnly(string value, string? expected) =>
        Assert.Equal(expected, LanHttps.NormalizeThumbprint(value));

    [Theory]
    [InlineData("urls", "http://localhost:5194", false)]
    [InlineData("urls", "http://127.0.0.1:5194;http://[::1]:5194", false)]
    [InlineData("urls", "http://+:5194", true)]
    [InlineData("urls", "http://*:5194", true)]
    [InlineData("urls", "http://0.0.0.0:5194", true)]
    [InlineData("urls", "http://localhost:5194;http://192.0.2.10:5194", true)]
    [InlineData("http_ports", "5194", true)]
    [InlineData("https_ports", "443", true)]
    [InlineData("Kestrel:Endpoints:Local:Url", "http://localhost:5000", false)]
    [InlineData("Kestrel:Endpoints:Lan:Url", "http://0.0.0.0:5000", true)]
    public void FindLanBinding_FindsEveryNonLoopbackBinding(string key, string value, bool lan)
    {
        string? found = LanHttps.FindLanBinding(Configuration((key, value)));

        if (lan)
            Assert.NotNull(found);
        else
            Assert.Null(found);
        Assert.Null(LanHttps.FindLanBinding(EmptyConfiguration()));
    }

    [Fact]
    public void RedirectLocation_UsesTheConfiguredHostAndPort_NeverTheRequest()
    {
        Assert.Equal("https://campusguard.test:5194/cameras?id=3",
            LanHttps.RedirectLocation(Settings(), PathString.Empty, new PathString("/cameras"), new QueryString("?id=3")));
        Assert.Equal("https://campusguard.test:5194/",
            LanHttps.RedirectLocation(Settings(), PathString.Empty, PathString.Empty, QueryString.Empty));

        var standardPort = Settings();
        standardPort.Port = 443;
        Assert.Equal("https://campusguard.test/login", LanHttps.PublicUrl(standardPort) + "login");
        Assert.Equal("https://[2001:db8::10]:5194/", LanHttps.PublicUrl(Settings(host: "2001:db8::10")));
    }

    [Fact]
    public void AllowedHosts_AreTheName_TheBoundAddress_AndThisPc()
    {
        Assert.Equal(new[] { Host, "192.0.2.10", "localhost", "127.0.0.1" }, LanHttps.AllowedHosts(Settings()));
        // 0.0.0.0 is not a host anyone types.
        Assert.Equal(new[] { Host, "localhost", "127.0.0.1" }, LanHttps.AllowedHosts(Settings(bind: "0.0.0.0")));
        Assert.Equal(new[] { Host, "[2001:db8::10]", "localhost", "127.0.0.1" }, LanHttps.AllowedHosts(Settings(bind: "2001:db8::10")));
    }

    // ---- Certificate -------------------------------------------------------------

    [Fact]
    public void Check_AGoodCertificate_HasNoErrorsOrWarnings()
    {
        using var certificate = NewCertificate(dns: new[] { Host }, ips: new[] { "192.0.2.10" });

        var check = LanHttps.Check(certificate, Settings(), DateTimeOffset.UtcNow);

        Assert.Empty(check.Errors);
        Assert.Empty(check.Warnings);
    }

    [Fact]
    public void Check_RefusesNoPrivateKey_TheWrongPurpose_AndAnyTimeOutsideTheValidity()
    {
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        using var good = NewCertificate(dns: new[] { Host }, ips: new[] { "192.0.2.10" }, notBefore: start, notAfter: start.AddDays(91));
        using var publicOnly = X509CertificateLoader.LoadCertificate(good.Export(X509ContentType.Cert));
        using var clientAuth = NewCertificate(dns: new[] { Host }, eku: "1.3.6.1.5.5.7.3.2");
        using var noEku = NewCertificate(dns: new[] { Host }, eku: null);

        Assert.Contains("has no private key", Single(LanHttps.Check(publicOnly, Settings(), DateTimeOffset.UtcNow).Errors));
        Assert.Contains("Server Authentication", Single(LanHttps.Check(clientAuth, Settings(), DateTimeOffset.UtcNow).Errors));
        Assert.Contains("Server Authentication", Single(LanHttps.Check(noEku, Settings(), DateTimeOffset.UtcNow).Errors));
        Assert.Contains("is not valid before", Single(LanHttps.Check(good, Settings(), start.AddDays(-1)).Errors));
        Assert.Contains("expired on", Single(LanHttps.Check(good, Settings(), start.AddDays(92)).Errors));
    }

    [Fact]
    public void Check_WarnsBeforeExpiry_AndWhenANameIsNotInTheSan()
    {
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        using var certificate = NewCertificate(dns: new[] { Host }, ips: new[] { "192.0.2.10" }, notBefore: start, notAfter: start.AddDays(91));
        using var noSan = NewCertificate(san: false);

        var expiring = LanHttps.Check(certificate, Settings(), start.AddDays(81));
        Assert.Empty(expiring.Errors);
        Assert.Contains("days left", Single(expiring.Warnings));

        var otherName = LanHttps.Check(certificate, Settings(host: "dashboard.test"), DateTimeOffset.UtcNow);
        Assert.Empty(otherName.Errors);
        Assert.Contains("Https:HostName dashboard.test is not in the SAN", Single(otherName.Warnings));

        var otherAddress = LanHttps.Check(certificate, Settings(bind: "192.0.2.11"), DateTimeOffset.UtcNow);
        Assert.Contains("Https:BindAddress 192.0.2.11 is not in the SAN", Single(otherAddress.Warnings));
        // Every address is not one the certificate can name.
        Assert.Empty(LanHttps.Check(certificate, Settings(bind: "0.0.0.0"), DateTimeOffset.UtcNow).Warnings);
        // An IP address as the host name is looked up among the SAN addresses.
        Assert.Empty(LanHttps.Check(certificate, Settings(host: "192.0.2.10"), DateTimeOffset.UtcNow).Warnings);

        Assert.Contains("no Subject Alternative Name", Single(LanHttps.Check(noSan, Settings(), DateTimeOffset.UtcNow).Warnings));
    }

    [Fact]
    public void Check_AWildcardCoversExactlyOneLabel()
    {
        using var certificate = NewCertificate(dns: new[] { "*.kust.test" }, ips: new[] { "192.0.2.10" });

        Assert.Empty(LanHttps.Check(certificate, Settings(host: "campusguard.kust.test"), DateTimeOffset.UtcNow).Warnings);
        Assert.Single(LanHttps.Check(certificate, Settings(host: "a.campusguard.kust.test"), DateTimeOffset.UtcNow).Warnings);
        Assert.Single(LanHttps.Check(certificate, Settings(host: "kust.test"), DateTimeOffset.UtcNow).Warnings);
    }

    [Fact]
    public void AdminWarning_ShowsOnlyInTheLast30Days_AndAfterExpiry()
    {
        var end = new DateTime(2027, 6, 30, 12, 0, 0, DateTimeKind.Utc);
        var status = new LanHttpsStatus(true, "https://campusguard.test:5194/", "THUMB", end);

        Assert.Null(LanHttpsStatus.Disabled.AdminWarning(end));
        Assert.Null(status.AdminWarning(end.AddDays(-31)));
        string soon = status.AdminWarning(end.AddDays(-10))!;
        Assert.Contains("runs out on", soon);
        Assert.Contains("(10 days)", soon);
        Assert.Contains("ran out on", status.AdminWarning(end.AddHours(1))!);

        // UI-PLAN P4: the screen shows no thumbprint and no file name of the runbook.
        Assert.Equal(
            "The HTTPS certificate runs out on " + end.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)
                + " (10 days). Ask the administrator to renew it.",
            soon);
        Assert.DoesNotContain("THUMB", soon);
        Assert.DoesNotContain("docs/", status.AdminWarning(end.AddHours(1))!);
    }

    // ---- Kestrel -----------------------------------------------------------------

    [Fact]
    public async Task Kestrel_ServesHttpsOnTheBoundAddress_AndOnLoopbackOnlyTheHubAndHealth()
    {
        await using var host = await HttpsHost.StartAsync();
        using var plain = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        using var secure = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            SslOptions = { RemoteCertificateValidationCallback = (_, cert, _, _) => cert?.GetCertHashString() == host.Thumbprint }
        });
        string http = $"http://127.0.0.1:{host.LoopbackPort}";
        string https = $"https://127.0.0.1:{host.HttpsPort}";
        string named = $"{Host}:{host.HttpsPort}";

        // The listeners are exactly the two from the Https section: Urls is ignored.
        Assert.Equal(new[] { https, http }.OrderBy(u => u), host.Urls.Select(u => u.TrimEnd('/')).OrderBy(u => u));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => plain.GetAsync($"http://127.0.0.1:{host.IgnoredUrlsPort}/healthz"));

        // Loopback HTTP: /healthz answers, everything else goes to the configured HTTPS name.
        Assert.Equal(HttpStatusCode.OK, (await plain.GetAsync(http + "/healthz")).StatusCode);
        var redirect = await plain.GetAsync(http + "/cameras?id=3");
        Assert.Equal(HttpStatusCode.PermanentRedirect, redirect.StatusCode);
        Assert.Equal($"https://{named}/cameras?id=3", redirect.Headers.Location!.OriginalString);
        var fromLocalhost = await Send(plain, HttpMethod.Get, http + "/login", r => r.Headers.Host = "localhost:" + host.LoopbackPort);
        Assert.Equal($"https://{named}/login", fromLocalhost.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(plain, HttpMethod.Get, http + "/login", r => r.Headers.Host = "evil.test")).StatusCode);

        // The Worker's hub on loopback: reached (401 without the key, 200 with it), never redirected.
        string negotiate = "/eventHub/negotiate?negotiateVersion=1";
        var anonymousHub = await Send(plain, HttpMethod.Post, http + negotiate);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousHub.StatusCode);
        Assert.Null(anonymousHub.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, (await Send(plain, HttpMethod.Post, http + negotiate, r => r.Headers.Add(EventPublisher.HeaderName, host.Key))).StatusCode);

        // Over HTTPS the hub does not exist, even with the key: a plain 404, not the not-found page.
        var hubOverHttps = await Send(secure, HttpMethod.Post, https + negotiate, r => r.Headers.Add(EventPublisher.HeaderName, host.Key));
        Assert.Equal(HttpStatusCode.NotFound, hubOverHttps.StatusCode);
        Assert.Null(hubOverHttps.Headers.Location);
        Assert.Equal(string.Empty, await hubOverHttps.Content.ReadAsStringAsync());

        // HTTPS for the configured name: HSTS, 30 days, nothing more.
        var health = await Send(secure, HttpMethod.Get, https + "/healthz", r => r.Headers.Host = named);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("max-age=2592000", Assert.Single(health.Headers.GetValues("Strict-Transport-Security")));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(secure, HttpMethod.Get, https + "/healthz", r => r.Headers.Host = "evil.test")).StatusCode);

        // The sign-in cookie is a __Host- cookie: Secure, HttpOnly, SameSite Lax, Path=/, no Domain.
        var signIn = await Send(secure, HttpMethod.Post, https + "/test-sign-in", r => r.Headers.Host = named);
        string cookie = Assert.Single(signIn.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        Assert.StartsWith(LanHttps.AuthCookieName.ToLowerInvariant() + "=", cookie);
        foreach (string attribute in new[] { "; path=/", "; secure", "; samesite=lax", "; httponly" })
            Assert.Contains(attribute, cookie);
        Assert.DoesNotContain("domain=", cookie);

        Assert.Equal(CookieSecurePolicy.Always, host.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.SecurePolicy);
        // The section's list replaced AllowedHosts=* from configuration (BindAddress is 127.0.0.1 here).
        Assert.Equal(new[] { Host, "127.0.0.1", "localhost" }, host.Services.GetRequiredService<IOptions<HostFilteringOptions>>().Value.AllowedHosts);
    }

    [Fact]
    public void Program_PutsTheHttpsListenersFirst_AndNeverRedirectsTheLoopbackHub()
    {
        string program = File.ReadAllText(Path.Combine(Ops2ServiceHostingTests.RepoRoot(), "CampusGuard.Web", "Program.cs"));

        Assert.DoesNotContain("UseHttpsRedirection(", program);
        int apply = program.IndexOf("LanHttps.Apply(builder, httpsSettings, httpsCertificate);", StringComparison.Ordinal);
        int build = program.IndexOf("var app = builder.Build();", StringComparison.Ordinal);
        int listeners = program.IndexOf("app.UseLanHttpsListeners(httpsSettings);", StringComparison.Ordinal);
        int exceptionHandler = program.IndexOf("app.UseExceptionHandler(", StringComparison.Ordinal);
        int hsts = program.IndexOf("app.UseHsts();", StringComparison.Ordinal);
        int authentication = program.IndexOf("app.UseAuthentication();", StringComparison.Ordinal);
        Assert.True(apply > 0 && apply < build, "LanHttps.Apply must run before the app is built.");
        Assert.True(build < listeners && listeners < exceptionHandler && exceptionHandler < hsts && hsts < authentication,
            "Pipeline order: UseLanHttpsListeners, UseExceptionHandler, UseHsts, UseAuthentication.");
        Assert.Contains("builder.Environment.IsProduction() && LanHttps.FindLanBinding(builder.Configuration)", program);

        string banner = File.ReadAllText(Path.Combine(Ops2ServiceHostingTests.RepoRoot(), "CampusGuard.Web", "Components", "Layout", "HealthBanner.razor"));
        Assert.Contains("_certificateWarning = scope?.IsUnscoped == true ? HttpsStatus.AdminWarning(_nowUtc) : null;", banner);
    }

    // ---- The real Web executable ---------------------------------------------------

    [Theory]
    [InlineData("--urls", "http://0.0.0.0:{port}")]
    [InlineData("--urls", "http://+:{port}")]
    [InlineData("--http_ports", "{port}")]
    public void Web_Production_RefusesPlainHttpBeyondThisPc(string option, string value)
    {
        string root = TestTempRoot.NewDirectory("ops2-https-lan");
        try
        {
            string binding = value.Replace("{port}", FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture));

            var run = Ops2ExitCodeTests.RunApp(Ops2ExitCodeTests.AppExecutable("CampusGuard.Web"),
                WebArguments(root, "Production", option, binding));

            Assert.True(run.ExitCode == 1, $"exit code {run.ExitCode}\n{run.Output}");
            Assert.Contains("Refusing to start: the dashboard would listen on", run.StdErr);
            Assert.Contains("over plain HTTP", run.StdErr);
            // A service has no console: the refusal is in the daily Web log too.
            Assert.Contains("Refusing to start: the dashboard would listen on", Ops2ExitCodeTests.ReadLogs(root));
            Assert.False(File.Exists(Path.Combine(root, "Data", "facerec.db")), "The Web must stop before it opens the database.");
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void Web_HttpsMode_RefusesAnUnusableSection_AndAnUnknownCertificate()
    {
        string root = TestTempRoot.NewDirectory("ops2-https-refuse");
        try
        {
            string port = FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture);
            string loopback = FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture);
            string[] section =
            {
                "--Https:Enabled=true", $"--Https:HostName={Host}", "--Https:BindAddress=127.0.0.1",
                $"--Https:Port={port}", $"--Https:LoopbackHttpPort={loopback}"
            };

            var bad = Ops2ExitCodeTests.RunApp(Ops2ExitCodeTests.AppExecutable("CampusGuard.Web"),
                WebArguments(root, "Development", section.Append("--Https:CertificateThumbprint=abc").Append("--Https:HostName=").ToArray()));
            // A thumbprint that names no certificate (the store is only read).
            var unknown = Ops2ExitCodeTests.RunApp(Ops2ExitCodeTests.AppExecutable("CampusGuard.Web"),
                WebArguments(root, "Production", section.Append("--Https:CertificateThumbprint=00112233445566778899AABBCCDDEEFF00112233").ToArray()));

            Assert.True(bad.ExitCode == 1, $"exit code {bad.ExitCode}\n{bad.Output}");
            Assert.Contains("Https:HostName must be a DNS name or an IP address", bad.StdErr);
            Assert.Contains("Https:CertificateThumbprint must be", bad.StdErr);
            Assert.True(unknown.ExitCode == 1, $"exit code {unknown.ExitCode}\n{unknown.Output}");
            Assert.Contains(@"certificate 00112233445566778899AABBCCDDEEFF00112233 (Https:CertificateThumbprint) not found in LocalMachine\My", unknown.StdErr);
            Assert.False(File.Exists(Path.Combine(root, "Data", "facerec.db")), "The Web must stop before it opens the database.");
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    // ---- Helpers -----------------------------------------------------------------

    private static HttpsSettings Settings(string host = Host, string bind = "192.0.2.10") => new()
    {
        Enabled = true,
        HostName = host,
        BindAddress = bind,
        Port = 5194,
        LoopbackHttpPort = 5193,
        CertificateThumbprint = "0123456789ABCDEF0123456789ABCDEF01234567"
    };

    private static IConfiguration EmptyConfiguration() => new ConfigurationBuilder().Build();

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static string Single(IReadOnlyList<string> items) => Assert.Single(items);

    private static X509Certificate2 NewCertificate(string[]? dns = null, string[]? ips = null, string? eku = LanHttps.ServerAuthenticationOid,
        bool san = true, DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + Host, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        if (eku is not null)
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(eku) }, false));
        if (san)
        {
            var names = new SubjectAlternativeNameBuilder();
            foreach (string name in dns ?? Array.Empty<string>())
                names.AddDnsName(name);
            foreach (string ip in ips ?? Array.Empty<string>())
                names.AddIpAddress(IPAddress.Parse(ip));
            request.CertificateExtensions.Add(names.Build());
        }

        var start = notBefore ?? DateTimeOffset.UtcNow.AddDays(-1);
        return request.CreateSelfSigned(start, notAfter ?? start.AddDays(91));
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, Action<HttpRequestMessage>? prepare = null)
    {
        var request = new HttpRequestMessage(method, url);
        prepare?.Invoke(request);
        return client.SendAsync(request);
    }

    private static string[] WebArguments(string root, string environment, params string[] extra)
    {
        string database = Path.Combine(root, "Data", "facerec.db");
        string enroll = Path.Combine(root, "Enroll");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        Directory.CreateDirectory(enroll);
        return new[]
        {
            "--contentRoot", Path.Combine(Ops2ServiceHostingTests.RepoRoot(), "CampusGuard.Web"),
            "--environment", environment,
            $"--RecognitionSettings:DatabasePath={database}",
            $"--RecognitionSettings:EnrollPath={enroll}",
            $"--Dashboard:DatabasePath={database}",
            $"--DataProtection:KeyRingPath={Path.Combine(root, "Keys")}",
            $"--AuthSecurity:InitialAdminPasswordFolder={Path.Combine(root, "Secrets")}",
            "--UseMockHardware=true", "--UseMockDatabase=false", "--UsePostgres=false", "--UseMockSimulator=false",
            "--AlertSettings:Email:Enabled=false"
        }.Concat(extra).ToArray();
    }

    /// <summary>
    /// A host built like the Web in HTTPS mode: <see cref="LanHttps.Apply"/>, then the
    /// pipeline order of Program.cs (listeners, HSTS, status pages, authentication), the
    /// publisher-only hub and /healthz. The HTTPS listener binds 127.0.0.1 here (a test
    /// cannot rely on a LAN address); Urls is set to a third port that must stay closed.
    /// </summary>
    private sealed class HttpsHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly X509Certificate2 _certificate;

        private HttpsHost(WebApplication app, X509Certificate2 certificate, string key, int httpsPort, int loopbackPort, int ignoredUrlsPort)
        {
            _app = app;
            _certificate = certificate;
            Key = key;
            HttpsPort = httpsPort;
            LoopbackPort = loopbackPort;
            IgnoredUrlsPort = ignoredUrlsPort;
        }

        public string Key { get; }

        public int HttpsPort { get; }

        public int LoopbackPort { get; }

        public int IgnoredUrlsPort { get; }

        public string Thumbprint => _certificate.Thumbprint;

        public ICollection<string> Urls => _app.Urls;

        public IServiceProvider Services => _app.Services;

        public static async Task<HttpsHost> StartAsync()
        {
            // Schannel needs a key it can open by name: round-trip through PKCS#12 (the
            // temporary key is removed when the certificate is disposed).
            using var generated = NewCertificate(dns: new[] { Host }, ips: new[] { "127.0.0.1" });
            var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), password: null);
            try
            {
                string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var settings = new HttpsSettings
                {
                    Enabled = true,
                    HostName = Host,
                    BindAddress = "127.0.0.1",
                    Port = FreePort(),
                    LoopbackHttpPort = FreePort(),
                    CertificateThumbprint = certificate.Thumbprint
                };
                int ignoredUrlsPort = FreePort();

                // Urls arrive as the Web gets them (read when the builder is created), with
                // preferHostingUrls=true, which would make Kestrel bind them instead of the
                // endpoints set in code.
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions
                {
                    Args = new[] { "--urls", $"http://127.0.0.1:{ignoredUrlsPort}", "--preferHostingUrls", "true" },
                    ContentRootPath = AppContext.BaseDirectory,
                    EnvironmentName = "HttpsTests"
                });
                builder.Configuration.Sources.Clear();
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [EventHubKeyProvider.KeySetting] = key,
                    ["AllowedHosts"] = "*",
                    // And again in the app configuration, as web.json would carry them.
                    ["urls"] = $"http://127.0.0.1:{ignoredUrlsPort}",
                    ["preferHostingUrls"] = "true"
                });
                builder.Logging.ClearProviders();

                builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
                builder.Services.AddSignalR();
                builder.Services.AddSingleton<EventHubKeyProvider>();
                builder.Services.AddSingleton<LiveEventFeed>();
                builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                    .AddCookie(o => o.LoginPath = "/login")
                    .AddEventPublisher();
                builder.Services.AddAuthorization(o => o.AddEventPublisherPolicy());
                LanHttps.Apply(builder, settings, certificate);

                var app = builder.Build();
                app.UseLanHttpsListeners(settings);
                app.UseExceptionHandler("/Error", createScopeForErrors: true);
                app.UseHsts();
                app.UseStatusCodePagesWithReExecute("/not-found");
                app.UseAuthentication();
                app.UseAuthorization();

                app.MapGet("/not-found", () => "the signed-in not-found page").RequireAuthorization();
                app.MapGet("/healthz", () => Results.Text("ok", "text/plain")).AllowAnonymous();
                app.MapPost("/test-sign-in", (HttpContext context) => context.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "admin") },
                        CookieAuthenticationDefaults.AuthenticationScheme))));
                app.MapEventPublisherHub();

                await app.StartAsync();
                return new HttpsHost(app, certificate, key, settings.Port, settings.LoopbackHttpPort, ignoredUrlsPort);
            }
            catch
            {
                certificate.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _certificate.Dispose();
        }
    }
}
