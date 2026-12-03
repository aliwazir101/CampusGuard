using CampusGuard.Core.Application.Diagnostics;

namespace CampusGuard.Tests;

public class SystemLogParserTests
{
    [Fact]
    public void ParsesStructuredWorkerEntry()
    {
        const string text = "2026-07-19T19:20:30.123+00:00 [INF] [VisionWorker] [CampusGuard.VisionWorker.CameraWorker] Camera started";

        var entry = Assert.Single(SystemLogParser.Parse(text, "worker-20260719.log"));

        Assert.Equal("Information", entry.Level);
        Assert.Equal("VisionWorker", entry.Service);
        Assert.Equal("CampusGuard.VisionWorker.CameraWorker", entry.Source);
        Assert.Equal("Camera started", entry.Message);
        Assert.Equal(DateTimeKind.Utc, entry.TimestampUtc.Kind);
    }

    [Fact]
    public void CameraNamedLoggerCategoryIsNotClassifiedAsDevice()
    {
        const string text = "2026-07-19T19:20:30Z [INF] [VisionWorker] [CampusGuard.VisionWorker.CameraWorker] [USB Camera [Group: Main Gates]] Connected";

        var entry = Assert.Single(SystemLogParser.Parse(text, "worker-20260719.log"));

        Assert.Equal("CampusGuard.VisionWorker.CameraWorker", entry.Source);
        Assert.Contains("USB Camera", entry.Device);
        Assert.Equal("Connected", entry.Message);
    }

    [Fact]
    public void ParsesStructuredWebEntry()
    {
        const string text = "2026-07-19T19:20:30.123+05:00 [WRN] [Web] [CampusGuard.Web.Program] Seed warning";

        var entry = Assert.Single(SystemLogParser.Parse(text, "web-20260719.log"));

        Assert.Equal("Warning", entry.Level);
        Assert.Equal("Web", entry.Service);
        Assert.Equal("Program", entry.ShortSource);
        Assert.Equal(new DateTime(2026, 7, 19, 14, 20, 30, 123, DateTimeKind.Utc), entry.TimestampUtc);
    }

    [Fact]
    public void ParsesLegacyTimeOnlyEntryUsingFileDate()
    {
        const string text = "[14:18:26 INF] Worker connected";

        var entry = Assert.Single(SystemLogParser.Parse(text, "worker-20260719.log"));

        Assert.Equal(new DateTime(2026, 7, 19, 14, 18, 26, DateTimeKind.Utc), entry.TimestampUtc);
        Assert.Equal("VisionWorker", entry.Service);
    }

    [Fact]
    public void CapturesMultilineExceptionDetails()
    {
        const string text = "2026-07-19T19:20:30.123Z [ERR] [Web] [Program] Failed\nSystem.InvalidOperationException: bad\n   at Demo.Run()";

        var entry = Assert.Single(SystemLogParser.Parse(text, "web-20260719.log"));

        Assert.Contains("InvalidOperationException", entry.Details);
        Assert.Contains("Demo.Run", entry.Details);
    }

    [Fact]
    public void SeparatesAdjacentEntries()
    {
        const string text = "2026-07-19T19:20:30Z [INF] [Web] [A] first\n2026-07-19T19:20:31Z [ERR] [Web] [B] second";

        var entries = SystemLogParser.Parse(text, "web-20260719.log");

        Assert.Equal(2, entries.Count);
        Assert.Equal("first", entries[0].Message);
        Assert.Equal("second", entries[1].Message);
    }

    [Fact]
    public void ExtractsBalancedCameraDeviceToken()
    {
        const string text = "[14:18:26 INF] [USB Camera [Group: Main Gates | Bldg: Main | Floor: Ground]] Stream health: 6 fps";

        var entry = Assert.Single(SystemLogParser.Parse(text, "worker-20260719.log"));

        Assert.Contains("USB Camera", entry.Device);
        Assert.Equal("Stream health: 6 fps", entry.Message);
    }

    [Theory]
    [InlineData("VRB", "Trace")]
    [InlineData("DBG", "Debug")]
    [InlineData("INF", "Information")]
    [InlineData("WRN", "Warning")]
    [InlineData("ERR", "Error")]
    [InlineData("FTL", "Critical")]
    public void NormalizesSerilogLevels(string input, string expected)
    {
        Assert.Equal(expected, SystemLogParser.NormalizeLevel(input));
    }

    [Fact]
    public void RedactsRtspCredentials()
    {
        string value = SystemLogParser.Redact("open rtsp://admin:secret123@192.168.1.20:554/live");

        Assert.DoesNotContain("secret123", value);
        Assert.Contains("rtsp://***:***@192.168.1.20", value);
    }

    [Fact]
    public void RedactsConnectionStringSecrets()
    {
        string value = SystemLogParser.Redact("Host=db;User Id=postgres;Password=topsecret;ApiKey=abc123");

        Assert.DoesNotContain("topsecret", value);
        Assert.DoesNotContain("abc123", value);
        Assert.Contains("Password=***", value);
        Assert.Contains("ApiKey=***", value);
    }

    [Fact]
    public void RedactsBearerTokens()
    {
        string value = SystemLogParser.Redact("Authorization: Bearer eyJhbGciOi.secret.signature");

        Assert.Equal("Authorization: Bearer ***", value);
    }

    [Fact]
    public void RedactsJsonSecrets()
    {
        string value = SystemLogParser.Redact("{\"sharedKey\":\"40984a\",\"mode\":\"live\"}");

        Assert.DoesNotContain("40984a", value);
        Assert.Contains("\"sharedKey\":\"***\"", value);
    }

    [Fact]
    public void RedactsSecretsInsideExceptionDetails()
    {
        const string text = "2026-07-19T19:20:30Z [ERR] [Web] [Program] Failed\nPassword=secret-value";

        var entry = Assert.Single(SystemLogParser.Parse(text, "web-20260719.log"));

        Assert.DoesNotContain("secret-value", entry.Details);
        Assert.Contains("Password=***", entry.Details);
    }

    [Fact]
    public void FilterAppliesAllDimensions()
    {
        var now = DateTime.UtcNow;
        var entries = new[]
        {
            new SystemLogEntry(now, "Error", "VisionWorker", "CameraWorker", "Gate Cam", "Connection failed", "timeout", "worker.log", 1),
            new SystemLogEntry(now, "Information", "Web", "Program", "", "Started", "", "web.log", 2)
        };

        var filtered = SystemLogParser.Filter(
            entries,
            now.AddMinutes(-1),
            now.AddMinutes(1),
            "Error",
            "VisionWorker",
            "CameraWorker",
            "Gate Cam",
            "timeout");

        var entry = Assert.Single(filtered);
        Assert.Equal("Connection failed", entry.Message);
    }

    [Fact]
    public void FilterSearchIsCaseInsensitive()
    {
        var now = DateTime.UtcNow;
        var entries = new[]
        {
            new SystemLogEntry(now, "Warning", "VisionWorker", "CameraWorker", "Dahua", "RTSP Timeout", "", "worker.log", 1)
        };

        var filtered = SystemLogParser.Filter(entries, now.AddMinutes(-1), now.AddMinutes(1), "", "", "", "", "rtsp timeout");

        Assert.Single(filtered);
    }

    [Fact]
    public void FilterSortsNewestFirst()
    {
        var now = DateTime.UtcNow;
        var entries = new[]
        {
            new SystemLogEntry(now.AddSeconds(-1), "Information", "Web", "A", "", "old", "", "web.log", 1),
            new SystemLogEntry(now, "Information", "Web", "A", "", "new", "", "web.log", 2)
        };

        var filtered = SystemLogParser.Filter(entries, now.AddMinutes(-1), now.AddMinutes(1), "", "", "", "", "");

        Assert.Equal("new", filtered[0].Message);
    }

    [Fact]
    public void EmptyContentReturnsNoEntries()
    {
        Assert.Empty(SystemLogParser.Parse(string.Empty, "worker-20260719.log"));
    }
}
