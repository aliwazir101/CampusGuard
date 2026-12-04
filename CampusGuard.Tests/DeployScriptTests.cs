using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2 commit 1: release capabilities and the SEC-1 retention rollback guard.
/// The deploy scripts run in Windows PowerShell 5.1 (powershell.exe), as on the
/// pilot. Every runtime they see is a fixture under TestTempRoot; no test
/// names a live path, publishes, or starts an app.
/// </summary>
public sealed class DeployScriptTests
{
    private const string Sec1RetentionCommit = "40423fd61252e8ecbc6618cfeba965f1d77c6a35";

    [Theory]
    [InlineData(Sec1RetentionCommit, "retention-dry-run")]
    [InlineData("HEAD", "retention-dry-run")]
    [InlineData("d90895a", "")] // SEC-1 3b, the commit before retention
    [InlineData("17b0ae9", "")] // the release the pilot runtime holds today
    public void CommitCapabilities_FollowGitAncestry(string commit, string expected)
    {
        var run = RunCommand(
            $"(Get-CgCommitCapabilities -RepositoryPath {Quote(RepoRoot())} -Commit {Quote(commit)}) -join ','");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Equal(expected, run.StdOut.Trim());
    }

    [Fact]
    public void CommitCapabilities_UnknownCommit_ThrowsInsteadOfGuessing()
    {
        var run = RunCommand(
            $"Get-CgCommitCapabilities -RepositoryPath {Quote(RepoRoot())} -Commit 'deadbeefdeadbeefdeadbeef'");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("merge-base --is-ancestor", run.All);
    }

    [Fact]
    public void ReleaseCapabilities_ComeFromReleaseJson_AndAMissingListMeansNone()
    {
        using var old = new RuntimeFixture(capable: false, runtimeRetention: false, releaseRetention: true);
        using var capable = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false);

        var run = RunCommand(
            $"'old=[' + ((Get-CgReleaseCapabilities -ReleaseDirectory {Quote(old.ReleaseDirectory)}) -join ',') + ']'; " +
            $"'new=[' + ((Get-CgReleaseCapabilities -ReleaseDirectory {Quote(capable.ReleaseDirectory)}) -join ',') + ']'");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains("old=[]", run.StdOut);
        Assert.Contains("new=[retention-dry-run]", run.StdOut);
    }

    [Theory]
    [InlineData(false, true, "False|runtime worker.json")]
    [InlineData(true, false, "True|runtime worker.json")]
    [InlineData(null, true, @"True|release Worker\appsettings.json")]
    [InlineData(null, false, @"False|release Worker\appsettings.json")]
    [InlineData(null, null, "True|not set")]
    public void RetentionSetting_RuntimeConfigWins_ThenTheReleaseAppsettings_ElseFailsClosed(
        bool? runtimeRetention, bool? releaseRetention, string expected)
    {
        using var fx = new RuntimeFixture(capable: false, runtimeRetention, releaseRetention);

        var run = RunCommand(RetentionProbe(fx));

        Assert.True(run.ExitCode == 0, run.All);
        Assert.StartsWith(expected, run.StdOut.Trim());
    }

    [Fact]
    public void RetentionSetting_UnreadableReleaseAppsettings_CountsAsEnabled()
    {
        using var fx = new RuntimeFixture(capable: false, runtimeRetention: null, releaseRetention: null,
            releaseAppsettings: "{ \"Retention\": { \"Enabled\": false, ");

        var run = RunCommand(RetentionProbe(fx));

        Assert.True(run.ExitCode == 0, run.All);
        Assert.StartsWith("True|release Worker\\appsettings.json could not be parsed", run.StdOut.Trim());
    }

    [Theory]
    // A release published before OPS-2 (no capabilities) whose runtime config enables retention.
    [InlineData(false, true, null, true)]
    // The realistic rollback: pre-SEC-1 releases ship Retention:Enabled=true in their own appsettings.
    [InlineData(false, null, true, true)]
    // The runtime config switches it off: the old release may start.
    [InlineData(false, false, true, false)]
    // A release from 40423fd or later may run with retention on (it honours DryRun).
    [InlineData(true, true, false, false)]
    public void Start_RollbackGuard_RefusesOnlyAnIncapableReleaseWithRetentionEnabled(
        bool capable, bool? runtimeRetention, bool? releaseRetention, bool refused)
    {
        using var fx = new RuntimeFixture(capable, runtimeRetention, releaseRetention);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        // The fixture release itself must verify, so the guard is what decides.
        Assert.Contains("Verified 3 files against RELEASE.json", run.All);
        if (refused)
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("Refusing to start release " + RuntimeFixture.ReleaseName, run.All);
            Assert.Contains("'retention-dry-run'", run.All);
            Assert.DoesNotContain("Rollback guard passed", run.All);
        }
        else
        {
            // Later checks may still stop a -WhatIf run on this machine (for
            // example the test host's own path contains "CampusGuard"); the
            // guard's verdict is the line it prints.
            Assert.Contains("Rollback guard passed", run.All);
            Assert.DoesNotContain("Refusing to start release", run.All);
        }
    }

    [Theory]
    [InlineData("-WebOnly")]
    [InlineData("-WorkerOnly")]
    public void Start_RollbackGuard_AppliesToEveryStartMode(string mode)
    {
        using var fx = new RuntimeFixture(capable: false, runtimeRetention: true, releaseRetention: null);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, mode, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Refusing to start release " + RuntimeFixture.ReleaseName, run.All);
    }

    [Fact]
    public void Publish_RecordsCapabilitiesComputedInTheCleanClone()
    {
        string publish = File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "Publish-Release.ps1"));
        string common = File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "CampusGuard.Common.ps1"));

        Assert.Contains("Get-CgCommitCapabilities -RepositoryPath $buildDir -Commit $commit", publish);
        Assert.Contains("capabilities  = [string[]]@($capabilities)", publish);
        Assert.Contains($"'retention-dry-run' = '{Sec1RetentionCommit}'", common);
    }

    [Fact]
    public void DeployScripts_AreAsciiWithCrlf()
    {
        foreach (string path in Directory.GetFiles(Path.Combine(RepoRoot(), "deploy"), "*.ps1"))
        {
            byte[] bytes = File.ReadAllBytes(path);
            string name = Path.GetFileName(path);
            Assert.True(bytes.All(b => b < 0x80),
                $"{name} must be ASCII: Windows PowerShell 5.1 reads a script without a BOM as ANSI.");
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] == (byte)'\n')
                    Assert.True(i > 0 && bytes[i - 1] == (byte)'\r', $"{name}: LF without CR at byte {i}.");
            }
        }
    }

    private static string RetentionProbe(RuntimeFixture fx) =>
        $"$r = Get-CgRetentionSetting -WorkerEnvironment (Read-CgConfig -Path {Quote(fx.WorkerJson)}) " +
        $"-WorkerDirectory {Quote(Path.Combine(fx.ReleaseDirectory, "Worker"))}; \"$($r.Enabled)|$($r.Source)\"";

    // ---- PowerShell runner -------------------------------------------------

    private sealed record PowerShellRun(int ExitCode, string StdOut, string StdErr)
    {
        public string All => StdOut + StdErr;
    }

    private static PowerShellRun RunScript(string script, params string[] arguments)
    {
        var psi = NewPowerShell();
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(Path.Combine(RepoRoot(), "deploy", script));
        foreach (string argument in arguments)
            psi.ArgumentList.Add(argument);
        return Run(psi);
    }

    private static PowerShellRun RunCommand(string body)
    {
        string script =
            "$ErrorActionPreference = 'Stop'\r\n" +
            "$ProgressPreference = 'SilentlyContinue'\r\n" +
            ". " + Quote(Path.Combine(RepoRoot(), "deploy", "CampusGuard.Common.ps1")) + "\r\n" +
            body;
        var psi = NewPowerShell();
        psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        return Run(psi);
    }

    private static ProcessStartInfo NewPowerShell()
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass" })
            psi.ArgumentList.Add(argument);
        return psi;
    }

    private static PowerShellRun Run(ProcessStartInfo psi)
    {
        using var process = Process.Start(psi)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("powershell.exe did not finish within 120 s.");
        }
        process.WaitForExit();
        return new PowerShellRun(process.ExitCode, stdout.Result, stderr.Result);
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }

    // ---- Runtime fixture ---------------------------------------------------

    /// <summary>
    /// A minimal runtime root: one release (two dummy executables and the
    /// Worker's appsettings.json, all hashed into RELEASE.json), current.txt,
    /// config\production\web.json + worker.json, an empty database file, an
    /// Enroll folder and a key-ring folder. Nothing in it can run.
    /// </summary>
    private sealed class RuntimeFixture : IDisposable
    {
        public const string ReleaseName = "20261204-1200-abcdef1";

        public RuntimeFixture(bool capable, bool? runtimeRetention, bool? releaseRetention, string? releaseAppsettings = null)
        {
            Root = TestTempRoot.NewDirectory("ops2-runtime");
            string data = Path.Combine(Root, "run");
            string database = Path.Combine(data, "Data", "facerec.db");
            string enroll = Path.Combine(data, "Enroll");
            string keys = Path.Combine(Root, "keys");
            Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            Directory.CreateDirectory(enroll);
            Directory.CreateDirectory(keys);
            File.WriteAllBytes(database, Array.Empty<byte>());

            string appsettings = releaseAppsettings ?? (releaseRetention is bool enabled
                ? Json(new Dictionary<string, object?> { ["Retention"] = new { Enabled = enabled, SweepIntervalHours = 6 } })
                : Json(new Dictionary<string, object?> { ["Logging"] = new { } }));
            var files = new Dictionary<string, byte[]>
            {
                [@"Web\CampusGuard.Web.exe"] = Encoding.ASCII.GetBytes("web"),
                [@"Worker\CampusGuard.VisionWorker.exe"] = Encoding.ASCII.GetBytes("worker"),
                [@"Worker\appsettings.json"] = Encoding.UTF8.GetBytes(appsettings)
            };
            foreach (var (path, bytes) in files)
            {
                string full = Path.Combine(ReleaseDirectory, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(full, bytes);
            }

            var manifest = new Dictionary<string, object?>
            {
                ["name"] = ReleaseName,
                ["commit"] = "abcdef1" + new string('0', 33),
                ["files"] = files.Select(f => new Dictionary<string, object>
                {
                    ["path"] = f.Key,
                    ["size"] = f.Value.Length,
                    ["sha256"] = Convert.ToHexString(SHA256.HashData(f.Value)).ToLowerInvariant()
                }).ToList()
            };
            if (capable)
                manifest["capabilities"] = new[] { "retention-dry-run" };
            File.WriteAllText(Path.Combine(ReleaseDirectory, "RELEASE.json"), Json(manifest));
            File.WriteAllText(Path.Combine(Root, "current.txt"), ReleaseName);

            string config = Path.Combine(Root, "config", "production");
            Directory.CreateDirectory(config);
            File.WriteAllText(Path.Combine(config, "web.json"), Json(new Dictionary<string, object?>
            {
                ["Urls"] = "http://localhost:5297",
                ["RecognitionSettings"] = new { DatabasePath = database, EnrollPath = enroll },
                ["DataProtection"] = new { KeyRingPath = keys },
                ["Dashboard"] = new { DatabasePath = database }
            }));
            var worker = new Dictionary<string, object?>
            {
                ["RecognitionSettings"] = new { DatabasePath = database, EnrollPath = enroll },
                ["DataProtection"] = new { KeyRingPath = keys },
                ["BroadcastSettings"] = new { EventHubUrl = "http://localhost:5297/eventHub" }
            };
            if (runtimeRetention is bool runtime)
                worker["Retention"] = new { Enabled = runtime, DryRun = true };
            File.WriteAllText(WorkerJson, Json(worker));
        }

        public string Root { get; }

        public string ReleaseDirectory => Path.Combine(Root, "releases", ReleaseName);

        public string WorkerJson => Path.Combine(Root, "config", "production", "worker.json");

        public void Dispose() => TestTempRoot.TryDelete(Root);

        private static string Json(object value) =>
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true });
    }
}
