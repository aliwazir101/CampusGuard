using System.Text;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Cameras;
using CampusGuard.Core.Application.Cameras.Commands;
using CampusGuard.Core.Application.Cameras.Queries;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Infrastructure.Security;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.HostedServices;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// SEC-1 commit 2: camera credentials protected at rest. Source never carries
/// userinfo; the protected value round-trips only with the right key ring; the
/// migration is idempotent and leaves no plain text in the database file or its
/// WAL; DTOs, broadcasts, logs and audit rows never carry a password.
/// </summary>
public sealed class Sec1CredentialTests : IDisposable
{
    private const string Password = "Pl41n-Secret#7@x";
    private static readonly string EncodedPassword = Uri.EscapeDataString(Password);

    private readonly List<string> _cleanup = new();

    public void Dispose()
    {
        foreach (string path in _cleanup)
            TestTempRoot.TryDelete(path, includeSiblings: true);
    }

    private string NewKeyRing(string name)
    {
        string dir = TestTempRoot.NewDirectory($"sec1-keys-{name}");
        _cleanup.Add(dir);
        return dir;
    }

    private static ICameraCredentialProtector Protector(string keyRing)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [CampusGuardDataProtection.KeyRingPathSetting] = keyRing })
            .Build();
        var services = new ServiceCollection();
        services.AddCampusGuardDataProtection(configuration, isProduction: true);
        return services.BuildServiceProvider().GetRequiredService<ICameraCredentialProtector>();
    }

    private static void AssertNoPassword(string? text)
    {
        Assert.DoesNotContain(Password, text ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain(EncodedPassword, text ?? "", StringComparison.Ordinal);
    }

    private static AuditEntry LatestAudit(IFaceDatabase db, string action) =>
        db.GetRecentAuditEntries(200).First(a => a.Action == action);

    // ---- URL split / compose / redact ---------------------------------------

    [Fact]
    public void Split_AtSignInPassword_UsesLastAtOfTheAuthority_AndRoundTrips()
    {
        const string url = "rtsp://admin:p@ss@192.168.1.108:554/cam/realmonitor?channel=1&subtype=0";

        var (clean, userInfo) = CameraSourceUrl.Split(url);

        Assert.Equal("rtsp://192.168.1.108:554/cam/realmonitor?channel=1&subtype=0", clean);
        Assert.Equal("admin:p@ss", userInfo);
        Assert.Equal(url, CameraSourceUrl.Compose(clean, userInfo));
        Assert.Equal("192.168.1.108:554", CameraSourceUrl.Endpoint(url));
        Assert.Equal("admin", CameraSourceUrl.UserName(userInfo));
    }

    [Fact]
    public void Split_Ipv6HostAndEncodedPassword()
    {
        string url = $"rtsp://admin:{EncodedPassword}@[fe80::1]:554/live";

        var (clean, userInfo) = CameraSourceUrl.Split(url);

        Assert.Equal("rtsp://[fe80::1]:554/live", clean);
        Assert.Equal($"admin:{EncodedPassword}", userInfo);
        Assert.Equal("[fe80::1]:554", CameraSourceUrl.Endpoint(clean));
        Assert.Equal(EncodedPassword, CameraSourceUrl.EncodedPassword(userInfo));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("rtsp://10.0.0.5/a@b")] // '@' after the authority is path, not userinfo
    [InlineData("http://camera.example/feed")]
    public void Split_SourcesWithoutUserInfo_AreUnchanged(string source)
    {
        var (clean, userInfo) = CameraSourceUrl.Split(source);
        Assert.Equal(source, clean);
        Assert.Null(userInfo);
        Assert.False(CameraSourceUrl.HasUserInfo(source));
    }

    [Fact]
    public void UsbIndex_IsNotANetworkSource()
    {
        Assert.False(CameraSourceUrl.IsNetwork("0"));
        Assert.Equal("USB device 0", CameraSourceUrl.Endpoint("0"));
        Assert.Equal("0", CameraSourceUrl.Compose("0", "admin:pw"));
    }

    [Fact]
    public void QueryStringCredentials_AreDetectedAndMaskedForDisplayAndLogs()
    {
        string url = $"http://cam.local/video.cgi?user=admin&pwd={Password}&ch=1";

        Assert.True(CameraSourceUrl.HasQueryCredential(url));
        Assert.False(CameraSourceUrl.HasQueryCredential("rtsp://10.0.0.5:554/cam/realmonitor?channel=1&subtype=0"));
        string display = CameraSourceUrl.Display(url);
        Assert.Contains("pwd=***", display);
        Assert.Contains("ch=1", display);
        AssertNoPassword(display);
        AssertNoPassword(CameraSourceUrl.Redact($"open {url} failed"));
    }

    [Fact]
    public void Redact_MasksUserInfoInFreeText()
    {
        string text = $"Could not open rtsp://admin:{Password}@10.0.0.5:554/live (timeout); retry http://u:{EncodedPassword}@cam/x";

        string redacted = CameraSourceUrl.Redact(text);

        AssertNoPassword(redacted);
        Assert.Contains("rtsp://***@10.0.0.5:554/live", redacted);
        Assert.Contains("http://***@cam/x", redacted);
        Assert.Equal("USB camera 0 opened", CameraSourceUrl.Redact("USB camera 0 opened"));
    }

    // ---- Protector ------------------------------------------------------------

    [Fact]
    public void Protector_RoundTrips_AndTheStoredValueHidesThePassword()
    {
        var protector = Protector(NewKeyRing("roundtrip"));
        string userInfo = CameraSourceUrl.BuildUserInfo("admin", Password);

        string blob = protector.Protect(userInfo);

        Assert.StartsWith(CameraCredentialFormat.Prefix, blob);
        AssertNoPassword(blob);
        Assert.True(protector.TryUnprotect(blob, out string back));
        Assert.Equal(userInfo, back);
    }

    [Fact]
    public void Protector_WrongKeyRing_FailsClosed()
    {
        string blob = Protector(NewKeyRing("ring-a")).Protect("admin:" + EncodedPassword);
        var other = Protector(NewKeyRing("ring-b"));

        Assert.False(other.TryUnprotect(blob, out string userInfo));
        Assert.Equal("", userInfo);
        Assert.False(other.TryUnprotect(CameraCredentialFormat.Prefix + "not-a-payload", out _));
        Assert.False(other.TryUnprotect("admin:" + EncodedPassword, out _)); // plain text is never accepted
    }

    [Fact]
    public void KeyRingPath_IsRequiredInProduction_AndMustExist()
    {
        var empty = new ConfigurationBuilder().Build();
        Assert.Throws<InvalidOperationException>(() => CampusGuardDataProtection.ResolveKeyRingPath(empty, isProduction: true));

        string missing = Path.Combine(TestTempRoot.RunRoot, "sec1-no-such-key-ring");
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [CampusGuardDataProtection.KeyRingPathSetting] = missing })
            .Build();
        Assert.Throws<InvalidOperationException>(() => CampusGuardDataProtection.ResolveKeyRingPath(configured, isProduction: true));
        Assert.False(Directory.Exists(missing));

        string db = Path.Combine(TestTempRoot.RunRoot, "sec1-dev-root", "Data", "facerec.db");
        var development = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["RecognitionSettings:DatabasePath"] = db })
            .Build();
        Assert.Equal(
            Path.Combine(TestTempRoot.RunRoot, "sec1-dev-root", "Keys"),
            CampusGuardDataProtection.ResolveKeyRingPath(development, isProduction: false));
    }

    // ---- Write guard (all three databases) -----------------------------------------

    [Fact]
    public void Guard_SqliteAndMock_RefuseUserInfoInSource_AndUnprotectedCredential()
    {
        string path = TestTempRoot.NewPath("sec1-cred-guard", ".db");
        _cleanup.Add(path);
        using var sqlite = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path);

        foreach (IFaceDatabase db in new IFaceDatabase[] { sqlite, new MockFaceDatabase() })
        {
            var inline = Assert.Throws<ArgumentException>(() => db.SaveCamera(new CameraDevice
            {
                Name = "Gate", Source = $"rtsp://admin:{EncodedPassword}@10.0.0.5/live", Direction = "Entry", Purpose = "Face"
            }));
            AssertNoPassword(inline.Message);

            var plain = Assert.Throws<ArgumentException>(() => db.SaveCamera(new CameraDevice
            {
                Name = "Gate", Source = "rtsp://10.0.0.5/live", SourceCredential = "admin:" + EncodedPassword,
                Direction = "Entry", Purpose = "Face"
            }));
            AssertNoPassword(plain.Message);

            Assert.DoesNotContain(db.GetCameras(), c => c.Name == "Gate");
        }
    }

    [Fact]
    public void Guard_Postgres_HasTheSameGuardColumnAndScrub()
    {
        string source = ReadSource("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs");

        int save = source.IndexOf("public int SaveCamera(CameraDevice camera)", StringComparison.Ordinal);
        Assert.True(save > 0);
        Assert.Contains("CameraCredentialFormat.EnsureStorable(camera);", source.Substring(save, 300));
        Assert.Contains("ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS SourceCredential TEXT NOT NULL DEFAULT '';", source);
        Assert.Contains("DoorControllerId, SourceCredential FROM Cameras;", source);
        Assert.Contains("SourceCredential = @cred", source);
        Assert.Contains("public bool ScrubFreedPages()", source);
    }

    // ---- Migration -----------------------------------------------------------------

    [Fact]
    public void Migration_PlainTextToProtected_IsIdempotent_AndLeavesNoPlainTextInTheFileOrWal()
    {
        string path = TestTempRoot.NewPath("sec1-cred-migration", ".db");
        _cleanup.Add(path);
        var protector = Protector(NewKeyRing("migration"));
        string[] oldPasswords = { "0ld-Pass-One-111", "0ld-Pass-Two-222", Password };

        using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
        {
            // A legacy row, edited a few times the old way (plain userinfo in Source),
            // by a connection WITHOUT secure_delete, so stale copies sit in free space.
            using (var raw = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = "INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose) VALUES ('Gate', $s, 1, 0, 'Entry', 'Face');";
                cmd.Parameters.AddWithValue("$s", $"rtsp://admin:{oldPasswords[0]}@10.0.0.5:554/live");
                cmd.ExecuteNonQuery();
                foreach (string pw in oldPasswords.Skip(1))
                {
                    using var update = raw.CreateCommand();
                    update.CommandText = "UPDATE Cameras SET Source = $s WHERE Name = 'Gate';";
                    update.Parameters.AddWithValue("$s", $"rtsp://admin:{Uri.EscapeDataString(pw)}@10.0.0.5:554/live");
                    update.ExecuteNonQuery();
                }
            }

            var first = CameraCredentialMigration.Run(db, protector, NullLogger.Instance);

            Assert.Equal(1, first.Migrated);
            Assert.Equal(0, first.Failed);
            Assert.True(first.Scrubbed);
            var camera = Assert.Single(db.GetCameras());
            Assert.Equal("rtsp://10.0.0.5:554/live", camera.Source);
            Assert.True(CameraCredentialFormat.IsProtected(camera.SourceCredential));
            Assert.True(protector.TryUnprotect(camera.SourceCredential, out string userInfo));
            Assert.Equal($"admin:{EncodedPassword}", userInfo);

            var audit = LatestAudit(db, AuditActions.CameraCredentialsMigrated);
            Assert.Equal("system", audit.Username);
            Assert.Contains("migrated=1", audit.Details);
            Assert.Contains("scrub=done", audit.Details);
            foreach (string pw in oldPasswords)
                Assert.DoesNotContain(pw, audit.Details + audit.Target, StringComparison.Ordinal);

            var second = CameraCredentialMigration.Run(db, protector, NullLogger.Instance);
            Assert.Equal(0, second.Migrated);
            Assert.Equal(1, second.Protected);
            Assert.Null(second.Scrubbed);
            Assert.Equal(camera.SourceCredential, Assert.Single(db.GetCameras()).SourceCredential);
        }

        SqliteConnection.ClearAllPools();
        foreach (string file in new[] { path, path + "-wal" }.Where(File.Exists))
        {
            string bytes = Encoding.Latin1.GetString(File.ReadAllBytes(file));
            foreach (string pw in oldPasswords.Select(Uri.EscapeDataString).Concat(oldPasswords))
                Assert.DoesNotContain(pw, bytes, StringComparison.Ordinal);
        }

        Assert.False(File.Exists(path + ".scrub-pending"));
    }

    [Fact]
    public void Migration_WithAProtectorThatCannotReadBack_LeavesTheRowUnchanged()
    {
        var db = new MockFaceDatabase();
        var camera = db.GetCameras().First();
        camera.Source = $"rtsp://admin:{EncodedPassword}@10.0.0.9/live"; // legacy row (in-memory store)

        var result = CameraCredentialMigration.Run(db, new BrokenProtector(), NullLogger.Instance);

        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Migrated);
        Assert.Equal("", db.GetCameras().First().SourceCredential);
        Assert.True(CameraSourceUrl.HasUserInfo(db.GetCameras().First().Source));
    }

    // ---- Save: Keep / Replace / Clear, audit without secret -------------------------------

    private (MockFaceDatabase Db, ICameraCredentialProtector Protector, SaveCameraCommandHandler Save) SaveFixture(string name)
    {
        var db = new MockFaceDatabase();
        var protector = Protector(NewKeyRing(name));
        return (db, protector, new SaveCameraCommandHandler(db, protector));
    }

    private static CameraDto NewDto(string source, int id = 0) =>
        new(id, "Gate [Group: Main | Bldg: A | Floor: G | Dept: Security]", source, true, false, "Entry", "Face");

    private static async Task<CameraDto> Display(IFaceDatabase db, int id) =>
        (await new GetCamerasQueryHandler(db).Handle(new GetCamerasQuery(), default)).Single(c => c.Id == id);

    private static string StoredUserInfo(IFaceDatabase db, ICameraCredentialProtector protector, int id)
    {
        var stored = db.GetCameras().Single(c => c.Id == id);
        Assert.True(protector.TryUnprotect(stored.SourceCredential, out string userInfo));
        return userInfo;
    }

    [Fact]
    public async Task Save_NewCameraWithPassword_StoresItProtected_AndAuditsWithoutTheSecret()
    {
        var (db, protector, save) = SaveFixture("save-new");

        int id = await save.Handle(new SaveCameraCommand(NewDto("rtsp://10.0.0.5:554/live"), "admin1",
            CameraCredentialChange.Replace("admin", Password)), default);

        var stored = db.GetCameras().Single(c => c.Id == id);
        Assert.Equal("rtsp://10.0.0.5:554/live", stored.Source);
        Assert.Equal(CameraSourceUrl.BuildUserInfo("admin", Password), StoredUserInfo(db, protector, id));

        var audit = LatestAudit(db, "CameraCreated");
        Assert.Equal("admin1", audit.Username);
        Assert.Contains("credential=set", audit.Details);
        Assert.Contains("endpoint=10.0.0.5:554", audit.Details);
        AssertNoPassword(audit.Details);
        AssertNoPassword(audit.Target);
    }

    [Fact]
    public async Task Save_KeepFromTheDisplayDto_LeavesTheProtectedValueByteForByte()
    {
        var (db, protector, save) = SaveFixture("save-keep");
        int id = await save.Handle(new SaveCameraCommand(NewDto("rtsp://10.0.0.5:554/live"), "admin1",
            CameraCredentialChange.Replace("admin", Password)), default);
        string blob = db.GetCameras().Single(c => c.Id == id).SourceCredential;

        var dto = await Display(db, id);
        await save.Handle(new SaveCameraCommand(dto with { Enabled = false }, "admin1"), default);

        var stored = db.GetCameras().Single(c => c.Id == id);
        Assert.False(stored.Enabled);
        Assert.Equal(blob, stored.SourceCredential);
        Assert.Contains("credential=unchanged", LatestAudit(db, "CameraUpdated").Details);
    }

    [Fact]
    public async Task Save_ReplaceUsernameOnly_KeepsTheStoredPassword()
    {
        var (db, protector, save) = SaveFixture("save-user");
        int id = await save.Handle(new SaveCameraCommand(NewDto("rtsp://10.0.0.5:554/live"), "admin1",
            CameraCredentialChange.Replace("admin", Password)), default);

        var dto = await Display(db, id);
        await save.Handle(new SaveCameraCommand(dto, "admin1", CameraCredentialChange.Replace("operator", null)), default);

        Assert.Equal($"operator:{EncodedPassword}", StoredUserInfo(db, protector, id));
        var audit = LatestAudit(db, "CameraUpdated");
        Assert.Contains("credential=changed", audit.Details);
        AssertNoPassword(audit.Details);
    }

    [Fact]
    public async Task Save_Clear_RemovesTheCredential()
    {
        var (db, _, save) = SaveFixture("save-clear");
        int id = await save.Handle(new SaveCameraCommand(NewDto("rtsp://10.0.0.5:554/live"), "admin1",
            CameraCredentialChange.Replace("admin", Password)), default);

        await save.Handle(new SaveCameraCommand(await Display(db, id), "admin1", CameraCredentialChange.Clear), default);

        Assert.Equal("", db.GetCameras().Single(c => c.Id == id).SourceCredential);
        Assert.Contains("credential=cleared", LatestAudit(db, "CameraUpdated").Details);
    }

    [Fact]
    public async Task Save_FullUrlWithUserInfo_IsSplitIntoCleanSourceAndProtectedCredential()
    {
        var (db, protector, save) = SaveFixture("save-url");

        int id = await save.Handle(new SaveCameraCommand(
            NewDto($"rtsp://admin:{EncodedPassword}@10.0.0.6:554/live"), "admin1"), default);

        Assert.Equal("rtsp://10.0.0.6:554/live", db.GetCameras().Single(c => c.Id == id).Source);
        Assert.Equal($"admin:{EncodedPassword}", StoredUserInfo(db, protector, id));
        AssertNoPassword(LatestAudit(db, "CameraCreated").Details);
    }

    [Fact]
    public async Task Save_LegacyPlainTextRow_IsProtectedOnTheNextSave()
    {
        var (db, protector, save) = SaveFixture("save-legacy");
        var legacy = db.GetCameras().First();
        legacy.Source = $"rtsp://admin:{EncodedPassword}@10.0.0.7/live"; // in-memory legacy row

        var dto = await Display(db, legacy.Id);
        Assert.True(dto.HasCredential);
        AssertNoPassword(dto.Source);
        await save.Handle(new SaveCameraCommand(dto, "admin1"), default);

        Assert.Equal("rtsp://10.0.0.7/live", db.GetCameras().Single(c => c.Id == legacy.Id).Source);
        Assert.Equal($"admin:{EncodedPassword}", StoredUserInfo(db, protector, legacy.Id));
        Assert.Contains("credential=protected", LatestAudit(db, "CameraUpdated").Details);
    }

    [Fact]
    public async Task Save_QueryStringPassword_IsRefused()
    {
        var (db, _, save) = SaveFixture("save-query");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => save.Handle(new SaveCameraCommand(
            NewDto($"http://cam.local/video.cgi?user=admin&pwd={Password}"), "admin1"), default));

        AssertNoPassword(ex.Message);
        Assert.DoesNotContain(db.GetCameras(), c => c.Source.Contains("cam.local", StringComparison.Ordinal));
    }

    [Fact]
    public void CredentialChange_ToString_NeverPrintsThePassword()
    {
        AssertNoPassword(CameraCredentialChange.Replace("admin", Password).ToString());
    }

    // ---- Server-side stream test ------------------------------------------------------

    [Fact]
    public async Task TestStream_ComposesTheStoredPasswordServerSide_AndRedactsTheResult()
    {
        var (db, protector, save) = SaveFixture("test-stream");
        int id = await save.Handle(new SaveCameraCommand(NewDto("rtsp://10.0.0.5:554/live"), "admin1",
            CameraCredentialChange.Replace("admin", Password)), default);
        var validator = new EchoValidator();

        var result = await new TestCameraStreamCommandHandler(db, protector, validator).Handle(
            new TestCameraStreamCommand(id, (await Display(db, id)).Source, CameraCredentialChange.Keep), default);

        Assert.Equal($"rtsp://admin:{EncodedPassword}@10.0.0.5:554/live", validator.LastUrl);
        Assert.False(result.Success);
        AssertNoPassword(result.Message);
        Assert.Contains("10.0.0.5:554", result.Message);
    }

    [Fact]
    public async Task TestStream_UnreadableCredential_FailsClosedWithoutTouchingTheCamera()
    {
        var (db, protector, save) = SaveFixture("test-stream-a");
        int id = await save.Handle(new SaveCameraCommand(NewDto("rtsp://10.0.0.5:554/live"), "admin1",
            CameraCredentialChange.Replace("admin", Password)), default);
        var validator = new EchoValidator();
        var otherRing = Protector(NewKeyRing("test-stream-b"));

        var result = await new TestCameraStreamCommandHandler(db, otherRing, validator).Handle(
            new TestCameraStreamCommand(id, (await Display(db, id)).Source, CameraCredentialChange.Keep), default);

        Assert.False(result.Success);
        Assert.Contains("cannot be read", result.Message);
        Assert.Null(validator.LastUrl);
    }

    [Fact]
    public async Task CredentialUsername_IsAvailableToTheWizard_ThePasswordIsNot()
    {
        var (db, protector, save) = SaveFixture("username");
        int id = await save.Handle(new SaveCameraCommand(NewDto("rtsp://10.0.0.5:554/live"), "admin1",
            CameraCredentialChange.Replace("operator", Password)), default);

        string username = await new GetCameraCredentialUsernameQueryHandler(db, protector)
            .Handle(new GetCameraCredentialUsernameQuery(id), default);

        Assert.Equal("operator", username);
    }

    // ---- DTOs and broadcasts ------------------------------------------------------------

    [Theory]
    [InlineData(typeof(CameraDto))]
    [InlineData(typeof(AccessLogDto))]
    [InlineData(typeof(PlateEventDto))]
    public void UiAndBroadcastModels_HaveNoCredentialField(Type model)
    {
        var names = model.GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(names, n =>
            n.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("UserInfo", StringComparison.OrdinalIgnoreCase) ||
            (n.Contains("Credential", StringComparison.OrdinalIgnoreCase) && n != "HasCredential"));
        Assert.Equal(typeof(bool), model.GetProperty("HasCredential")?.PropertyType ?? typeof(bool));
    }

    [Fact]
    public async Task CameraDto_CarriesTheDisplaySourceAndOnlyAFlag()
    {
        var (db, _, save) = SaveFixture("dto");
        int id = await save.Handle(new SaveCameraCommand(NewDto("rtsp://10.0.0.5:554/live"), "admin1",
            CameraCredentialChange.Replace("admin", Password)), default);

        var dto = await Display(db, id);

        Assert.True(dto.HasCredential);
        Assert.Equal("rtsp://10.0.0.5:554/live", dto.Source);
        AssertNoPassword(dto.ToString());
    }

    // ---- Worker ---------------------------------------------------------------------------

    [Fact]
    public void Worker_ConnectSource_ComposesAtConnectTime_AndFailsClosed()
    {
        var protector = Protector(NewKeyRing("worker-a"));
        var camera = new CameraConfig
        {
            Name = "Gate",
            Source = "rtsp://10.0.0.5:554/live",
            SourceCredential = protector.Protect("admin:" + EncodedPassword)
        };

        Assert.Equal($"rtsp://admin:{EncodedPassword}@10.0.0.5:554/live", CameraConnectSource.Resolve(camera, protector));
        Assert.Throws<CameraCredentialUnavailableException>(() =>
            CameraConnectSource.Resolve(camera, Protector(NewKeyRing("worker-b"))));
        Assert.Throws<CameraCredentialUnavailableException>(() => CameraConnectSource.Resolve(camera, null));

        var usb = new CameraConfig { Name = "USB", Source = "0" };
        Assert.Equal("0", CameraConnectSource.Resolve(usb, null));

        var legacy = new CameraConfig { Name = "Old", Source = $"rtsp://admin:{EncodedPassword}@10.0.0.8/live" };
        Assert.True(CameraConnectSource.IsLegacyPlainText(legacy));
        Assert.Equal(legacy.Source, CameraConnectSource.Resolve(legacy, null));
    }

    [Fact]
    public void Worker_ChangedCredential_RestartsThePipeline()
    {
        var running = new CameraConfig { Id = 4, Name = "Gate", Source = "rtsp://10.0.0.5/live", SourceCredential = "enc:v1:a" };
        var same = new CameraConfig { Id = 4, Name = "Gate", Source = "rtsp://10.0.0.5/live", SourceCredential = "enc:v1:a" };
        var changed = new CameraConfig { Id = 4, Name = "Gate", Source = "rtsp://10.0.0.5/live", SourceCredential = "enc:v1:b" };

        Assert.False(CameraRuntimeConfiguration.RequiresRestart(running, same));
        Assert.True(CameraRuntimeConfiguration.RequiresRestart(running, changed));
    }

    [Fact]
    public void LogSites_UseTheSharedRedaction()
    {
        Assert.Contains("CameraSourceUrl.Redact(source)",
            ReadSource("CampusGuard.Infrastructure", "Hardware", "OpenCvCameraAdapter.cs"));
        Assert.Contains("CameraSourceUrl.Redact(cam.Source)",
            ReadSource("CampusGuard.VisionWorker", "Enrollment", "EnrollmentCapture.cs"));

        string worker = ReadSource("CampusGuard.VisionWorker", "HostedServices", "CameraWorker.cs");
        Assert.Contains("CameraSourceUrl.Redact(source)", worker);
        Assert.Contains("MaskSource(ex.Message)", worker);
        Assert.DoesNotContain("ConnectAsync(cam.Source)", worker);
    }

    // ---- helpers --------------------------------------------------------------------------

    private static string ReadSource(params string[] parts)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;

        Assert.NotNull(current);
        string path = parts.Aggregate(current!.FullName, Path.Combine);
        Assert.True(File.Exists(path), $"Expected source file was not found: {path}");
        return File.ReadAllText(path);
    }

    private sealed class EchoValidator : IRtspValidator
    {
        public string? LastUrl { get; private set; }

        public Task<RtspValidationResult> ValidateStreamAsync(string sourceUrl)
        {
            LastUrl = sourceUrl;
            return Task.FromResult(new RtspValidationResult(false, $"Could not open stream {sourceUrl} (password {Password})"));
        }
    }

    private sealed class BrokenProtector : ICameraCredentialProtector
    {
        public string Protect(string userInfo) => CameraCredentialFormat.Prefix + "opaque";

        public bool TryUnprotect(string? stored, out string userInfo)
        {
            userInfo = "";
            return false;
        }
    }
}
