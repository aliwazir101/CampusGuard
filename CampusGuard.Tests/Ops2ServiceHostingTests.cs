using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CampusGuard.Infrastructure.Hosting;
using CampusGuard.Infrastructure.Security;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2 commit 2: what the Windows services need from the apps. The runtime config
/// file (--runtime-config) and its refusals, and the key-ring-protected hub key file
/// the Web creates and the Worker reads. Every file lives under TestTempRoot.
/// </summary>
public sealed class Ops2ServiceHostingTests
{
    // ---- RuntimeConfigFile -------------------------------------------------

    [Theory]
    [InlineData(new[] { "--runtime-config", @"C:\rt\web.json" }, @"C:\rt\web.json")]
    [InlineData(new[] { "--environment", "Production", "--RUNTIME-CONFIG", @"C:\rt\worker.json" }, @"C:\rt\worker.json")]
    [InlineData(new[] { @"--runtime-config=C:\rt\web.json" }, @"C:\rt\web.json")]
    [InlineData(new[] { "--urls", "http://localhost:5291" }, null)]
    public void RuntimeConfig_FindPath_ReadsBothArgumentForms(string[] args, string? expected)
    {
        Assert.Equal(expected, RuntimeConfigFile.FindPath(args));
    }

    [Fact]
    public void RuntimeConfig_FindPath_RefusesAMissingPath()
    {
        Assert.Throws<ArgumentException>(() => RuntimeConfigFile.FindPath(new[] { "--runtime-config" }));
        Assert.Throws<ArgumentException>(() => RuntimeConfigFile.FindPath(new[] { "--runtime-config", "--environment" }));
        Assert.Throws<ArgumentException>(() => RuntimeConfigFile.FindPath(new[] { "--runtime-config=" }));
    }

    [Fact]
    public void RuntimeConfig_Load_FlattensLikeReadCgConfig_AndSkipsDocumentationKeys()
    {
        string file = WriteJson("""
            {
              "_comment": "ignored",
              "Urls": "http://localhost:5194",
              "RecognitionSettings": { "DatabasePath": "D:\\run\\Data\\facerec.db", "FaceDetectionMaxSidePx": 1280, "_comment_caps": "ignored" },
              "EventHub": { "SharedKeyFile": "D:\\rt\\secrets\\hubkey\\production.hubkey.dp" },
              "BroadcastSettings": { "EventHubKeyFile": "D:\\rt\\secrets\\hubkey\\production.hubkey.dp" },
              "CameraSettings": { "LiveHttpSources": [ "https://a.example/feed", "https://b.example/feed" ] },
              "Retention": { "Enabled": false, "DryRun": true, "Note": null },
              "MinDetectionScore": 0.8
            }
            """);

        var values = RuntimeConfigFile.Load(file);

        Assert.Equal("http://localhost:5194", values["Urls"]);
        Assert.Equal(@"D:\run\Data\facerec.db", values["RecognitionSettings:DatabasePath"]);
        Assert.Equal("1280", values["RecognitionSettings:FaceDetectionMaxSidePx"]);
        Assert.Equal(@"D:\rt\secrets\hubkey\production.hubkey.dp", values["EventHub:SharedKeyFile"]);
        Assert.Equal(@"D:\rt\secrets\hubkey\production.hubkey.dp", values["BroadcastSettings:EventHubKeyFile"]);
        Assert.Equal("https://b.example/feed", values["CameraSettings:LiveHttpSources:1"]);
        Assert.Equal("false", values["Retention:Enabled"]);
        Assert.Equal("true", values["Retention:DryRun"]);
        Assert.Equal("0.8", values["MinDetectionScore"]);
        Assert.DoesNotContain(values.Keys, k => k.Contains("_comment", StringComparison.Ordinal));
        Assert.False(values.ContainsKey("Retention:Note"));
    }

    [Theory]
    [InlineData("""{ "ApiKey": "x" }""", "ApiKey")]
    [InlineData("""{ "Secrets": { "Hub": "x" } }""", "Secrets")]
    [InlineData("""{ "EventHub": { "SharedKey": "x" } }""", "EventHub:SharedKey")]
    [InlineData("""{ "BroadcastSettings": { "EventHubKey": "x" } }""", "BroadcastSettings:EventHubKey")]
    [InlineData("""{ "AlertSettings": { "Email": { "Password": "x" } } }""", "AlertSettings:Email:Password")]
    [InlineData("""{ "Auth": { "RefreshToken": "x" } }""", "Auth:RefreshToken")]
    [InlineData("""{ "Cameras": { "Main:Gate": "x" } }""", "Main:Gate")]
    public void RuntimeConfig_Load_RefusesSecretsAndSectionSeparators_WithoutEchoingValues(string json, string named)
    {
        string file = WriteJson(json.Replace("\"x\"", "\"do-not-echo-this-value\""));

        var error = Assert.Throws<InvalidDataException>(() => RuntimeConfigFile.Load(file));

        Assert.Contains(named, error.Message);
        Assert.DoesNotContain("do-not-echo-this-value", error.Message);
    }

    [Theory]
    [InlineData("[ 1, 2 ]")]
    [InlineData("{ \"Urls\": ")]
    public void RuntimeConfig_Load_RefusesMalformedFiles(string json)
    {
        Assert.Throws<InvalidDataException>(() => RuntimeConfigFile.Load(WriteJson(json)));
    }

    [Fact]
    public void RuntimeConfig_TryAdd_WinsOverAppsettingsEnvironmentAndCommandLine()
    {
        string file = WriteJson("""{ "RecognitionSettings": { "DatabasePath": "D:\\from-runtime-config.db" } }""");
        string[] args = { "--runtime-config", file, "--RecognitionSettings:DatabasePath=D:\\from-command-line.db" };
        var builder = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RecognitionSettings:DatabasePath"] = @"D:\from-appsettings.db",
                ["RecognitionSettings:EnrollPath"] = @"D:\enroll-from-appsettings"
            })
            .AddCommandLine(args);

        bool added = RuntimeConfigFile.TryAdd(builder, args, out string? path, out string? error);
        IConfiguration configuration = builder.Build();

        Assert.True(added, error);
        Assert.Equal(Path.GetFullPath(file), path);
        Assert.Equal(@"D:\from-runtime-config.db", configuration["RecognitionSettings:DatabasePath"]);
        Assert.Equal(@"D:\enroll-from-appsettings", configuration["RecognitionSettings:EnrollPath"]);
    }

    [Fact]
    public void RuntimeConfig_TryAdd_WithoutTheArgument_ChangesNothing()
    {
        var builder = new ConfigurationBuilder();

        Assert.True(RuntimeConfigFile.TryAdd(builder, new[] { "--urls", "http://localhost:5291" }, out string? path, out string? error));
        Assert.Null(path);
        Assert.Null(error);
        Assert.Empty(builder.Sources);
    }

    [Fact]
    public void RuntimeConfig_TryAdd_MissingOrRefusedFile_FailsWithAMessage()
    {
        string missing = TestTempRoot.NewPath("ops2-missing", ".json");
        string refused = WriteJson("""{ "EventHub": { "SharedKey": "do-not-echo-this-value" } }""");

        Assert.False(RuntimeConfigFile.TryAdd(new ConfigurationBuilder(), new[] { "--runtime-config", missing }, out _, out string? missingError));
        Assert.False(RuntimeConfigFile.TryAdd(new ConfigurationBuilder(), new[] { "--runtime-config", refused }, out _, out string? refusedError));

        Assert.StartsWith("Refusing to start:", missingError);
        Assert.Contains("not found", missingError);
        Assert.StartsWith("Refusing to start:", refusedError);
        Assert.DoesNotContain("do-not-echo-this-value", refusedError);
    }

    [Fact]
    public void RuntimeConfig_ShippedProductionConfigs_PassTheAppsRules()
    {
        foreach (string name in new[] { "web.json", "worker.json" })
        {
            var values = RuntimeConfigFile.Load(Path.Combine(RepoRoot(), "deploy", "config", "production", name));
            Assert.NotEmpty(values);
        }
    }

    // ---- ProtectedSecretFile and the hub key ------------------------------

    [Fact]
    public void ProtectedSecret_CreatedOnce_NeverOverwritten_AndReadableWithTheSameRing()
    {
        string ring = TestTempRoot.NewDirectory("ops2-ring");
        string folder = TestTempRoot.NewDirectory("ops2-hubkey");
        string path = Path.Combine(folder, "production.hubkey.dp");
        try
        {
            var web = new ProtectedSecretFile(Provider(ring), ProtectedSecretFile.EventHubKeyPurpose);
            (string secret, bool created) = web.ReadOrCreate(path);
            byte[] written = File.ReadAllBytes(path);
            (string again, bool createdAgain) = web.ReadOrCreate(path);

            Assert.True(created);
            Assert.False(createdAgain);
            Assert.Equal(secret, again);
            Assert.Equal(written, File.ReadAllBytes(path));
            Assert.True(secret.Length >= ProtectedSecretFile.MinimumSecretLength);
            Assert.Matches("^[A-Za-z0-9_-]+$", secret);
            string text = Encoding.ASCII.GetString(written);
            Assert.StartsWith(ProtectedSecretFile.Prefix, text);
            Assert.DoesNotContain(secret, text);
            Assert.Equal(new[] { path }, Directory.GetFiles(folder));

            // The Worker: another process, same key ring folder.
            var worker = new ProtectedSecretFile(Provider(ring), ProtectedSecretFile.EventHubKeyPurpose);
            Assert.Equal(secret, worker.Read(path));
        }
        finally
        {
            TestTempRoot.TryDelete(folder);
            TestTempRoot.TryDelete(ring);
        }
    }

    [Fact]
    public void ProtectedSecret_OtherRingOrPurposeOrPlainText_IsRefused()
    {
        string ring = TestTempRoot.NewDirectory("ops2-ring");
        string otherRing = TestTempRoot.NewDirectory("ops2-ring-other");
        string folder = TestTempRoot.NewDirectory("ops2-hubkey");
        string path = Path.Combine(folder, "production.hubkey.dp");
        string plain = Path.Combine(folder, "plain.hubkey.dp");
        try
        {
            new ProtectedSecretFile(Provider(ring), ProtectedSecretFile.EventHubKeyPurpose).ReadOrCreate(path);
            File.WriteAllText(plain, new string('a', 64));

            Assert.ThrowsAny<CryptographicException>(() =>
                new ProtectedSecretFile(Provider(otherRing), ProtectedSecretFile.EventHubKeyPurpose).Read(path));
            Assert.ThrowsAny<CryptographicException>(() =>
                new ProtectedSecretFile(Provider(ring), "CampusGuard.Other.v1").Read(path));
            Assert.Throws<InvalidDataException>(() =>
                new ProtectedSecretFile(Provider(ring), ProtectedSecretFile.EventHubKeyPurpose).Read(plain));
            Assert.Throws<FileNotFoundException>(() =>
                new ProtectedSecretFile(Provider(ring), ProtectedSecretFile.EventHubKeyPurpose).Read(Path.Combine(folder, "missing.dp")));
        }
        finally
        {
            TestTempRoot.TryDelete(folder);
            TestTempRoot.TryDelete(ring);
            TestTempRoot.TryDelete(otherRing);
        }
    }

    [Fact]
    public void WebHubKey_ConfiguredKeyWins_ElseTheFileIsCreated_ElseNone()
    {
        string ring = TestTempRoot.NewDirectory("ops2-ring");
        string folder = TestTempRoot.NewDirectory("ops2-hubkey");
        string file = Path.Combine(folder, "production.hubkey.dp");
        try
        {
            var logger = new ListLogger<EventHubKeyProvider>();
            var direct = new EventHubKeyProvider(Config(("EventHub:SharedKey", "direct-key"), ("EventHub:SharedKeyFile", file)),
                Provider(ring), logger);
            Assert.Equal("direct-key", direct.Key);
            Assert.False(File.Exists(file));

            var fromFile = new EventHubKeyProvider(Config(("EventHub:SharedKeyFile", file)), Provider(ring), logger);
            string? created = fromFile.Key;
            Assert.NotNull(created);
            Assert.True(File.Exists(file));
            Assert.Equal(created, new EventHubKeyProvider(Config(("EventHub:SharedKeyFile", file)), Provider(ring), logger).Key);

            Assert.Null(new EventHubKeyProvider(Config(), Provider(ring), logger).Key);
            Assert.Contains(logger.Lines, l => l.Contains("EventHub key file created", StringComparison.Ordinal));
            Assert.DoesNotContain(logger.Lines, l => l.Contains(created!, StringComparison.Ordinal) || l.Contains("direct-key", StringComparison.Ordinal));
        }
        finally
        {
            TestTempRoot.TryDelete(folder);
            TestTempRoot.TryDelete(ring);
        }
    }

    [Fact]
    public void WebHubKey_UnreadableFile_ClosesTheHubInsteadOfReplacingTheKey()
    {
        string ring = TestTempRoot.NewDirectory("ops2-ring");
        string folder = TestTempRoot.NewDirectory("ops2-hubkey");
        string file = Path.Combine(folder, "production.hubkey.dp");
        try
        {
            File.WriteAllText(file, ProtectedSecretFile.Prefix + "not-a-protected-payload");
            byte[] before = File.ReadAllBytes(file);
            var logger = new ListLogger<EventHubKeyProvider>();

            var provider = new EventHubKeyProvider(Config(("EventHub:SharedKeyFile", file)), Provider(ring), logger);

            Assert.Null(provider.Key);
            Assert.Equal(before, File.ReadAllBytes(file));
            Assert.Contains(logger.Lines, l => l.Contains("stays CLOSED", StringComparison.Ordinal));
        }
        finally
        {
            TestTempRoot.TryDelete(folder);
            TestTempRoot.TryDelete(ring);
        }
    }

    [Fact]
    public async Task WorkerBroadcaster_WaitsForTheKeyFile_ThenReadsWhatTheWebCreated()
    {
        string ring = TestTempRoot.NewDirectory("ops2-ring");
        string folder = TestTempRoot.NewDirectory("ops2-hubkey");
        string file = Path.Combine(folder, "production.hubkey.dp");
        using var stopping = new CancellationTokenSource();
        var logger = new ListLogger<LiveEventBroadcaster>();
        var broadcaster = new LiveEventBroadcaster(logger,
            Options.Create(new BroadcastSettings { EventHubUrl = "http://127.0.0.1:9/eventHub", EventHubKeyFile = file }),
            Provider(ring))
        {
            KeyFileRetryInterval = TimeSpan.FromMilliseconds(50)
        };
        try
        {
            Assert.True(broadcaster.IsConfigured);
            await broadcaster.StartAsync(stopping.Token);
            await WaitUntil(() => logger.Lines.Any(l => l.Contains("EventHub key file not found yet", StringComparison.Ordinal)));

            // The Web's first start creates the file.
            (string secret, _) = new ProtectedSecretFile(Provider(ring), ProtectedSecretFile.EventHubKeyPurpose).ReadOrCreate(file);

            await WaitUntil(() => logger.Lines.Any(l => l.Contains("EventHub key: read from", StringComparison.Ordinal)));
            Assert.Single(logger.Lines, l => l.Contains("not found yet", StringComparison.Ordinal));
            Assert.DoesNotContain(logger.Lines, l => l.Contains(secret, StringComparison.Ordinal));
        }
        finally
        {
            stopping.Cancel();
            await broadcaster.DisposeAsync();
            TestTempRoot.TryDelete(folder);
            TestTempRoot.TryDelete(ring);
        }
    }

    // ---- Helpers -----------------------------------------------------------

    private static IDataProtectionProvider Provider(string keyRing)
    {
        var services = new ServiceCollection();
        CampusGuardDataProtection.AddCampusGuardDataProtection(services,
            Config(("DataProtection:KeyRingPath", keyRing)), isProduction: true);
        return services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>();
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static string WriteJson(string json)
    {
        string path = TestTempRoot.NewPath("ops2-config", ".json");
        File.WriteAllText(path, json);
        return path;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "Timed out waiting for the condition.");
            await Task.Delay(20);
        }
    }

    internal static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        private readonly object _sync = new();
        private readonly List<string> _lines = new();

        public IReadOnlyList<string> Lines
        {
            get { lock (_sync) return _lines.ToArray(); }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_sync)
                _lines.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }
}
