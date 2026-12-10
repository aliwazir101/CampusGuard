using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2 commit 1: release capabilities and the SEC-1 retention rollback guard.
/// OPS-2 commit 2: the Windows service scripts (-WhatIf plans and refusals).
/// OPS-2 commit 2b1: the key ring is required only for credential-protection
/// releases (and as a service), so a pre-SEC-1 release can start again.
/// OPS-2 commit 2b2: Reset-AdminPassword.ps1 (capability, -WhatIf plan, refusals).
/// The deploy scripts run in Windows PowerShell 5.1 (powershell.exe), as on the
/// pilot. Every runtime they see is a fixture under TestTempRoot; no test
/// names a live path, publishes, installs a service, or starts an app.
/// </summary>
public sealed class DeployScriptTests
{
    private const string Sec1RetentionCommit = "40423fd61252e8ecbc6618cfeba965f1d77c6a35";
    private const string Sec1CredentialCommit = "0c1431c5fe2aac2eda5965c989fb1f7f3e4894f0";

    [Theory]
    [InlineData(Sec1RetentionCommit, "credential-protection,retention-dry-run")]
    [InlineData("HEAD", "credential-protection,retention-dry-run")]
    [InlineData("d90895a", "credential-protection")] // SEC-1 3b, the commit before retention
    [InlineData(Sec1CredentialCommit, "credential-protection")]
    [InlineData(Sec1CredentialCommit + "~1", "")] // SEC-1 audit, the commit before credentials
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
        Assert.Contains("new=[credential-protection,retention-dry-run]", run.StdOut);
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
        Assert.Contains(
            "$capabilities = Merge-CgCapabilities -Ancestry $capabilities -Declared (Get-CgDeclaredCapabilities -RepositoryPath $buildDir)",
            publish);
        Assert.Contains("capabilities  = [string[]]@($capabilities)", publish);
        Assert.Contains($"'retention-dry-run' = '{Sec1RetentionCommit}'", common);
        Assert.Contains($"'credential-protection' = '{Sec1CredentialCommit}'", common);
    }

    [Fact]
    public void DeployScripts_AreAsciiWithCrlf()
    {
        string deploy = Path.Combine(RepoRoot(), "deploy");
        foreach (string path in Directory.GetFiles(deploy, "*.ps1").Append(Path.Combine(deploy, "release-capabilities.txt")))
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

    // ---- OPS-2 commit 2b1: key ring by capability ---------------------------

    [Theory]
    // The pilot's rollback target, 17b0ae9 (pre-SEC-1), with its config: no key ring at all.
    [InlineData(false, false, false, null)]
    // A pre-SEC-1 release never reads the setting, so a stale value is not checked either.
    [InlineData(false, true, false, null)]
    // From 0c1431c on the key ring is required: setting missing, folder missing, both present.
    [InlineData(true, false, false, "web.json must set DataProtection:KeyRingPath")]
    [InlineData(true, true, false, "Key ring folder not found")]
    [InlineData(true, true, true, null)]
    public void Start_KeyRing_IsRequiredOnlyForAReleaseWithCredentialProtection(
        bool credentialProtection, bool keyRingConfig, bool keyRingFolder, string? refusal)
    {
        using var fx = new RuntimeFixture(capable: credentialProtection, runtimeRetention: false, releaseRetention: true,
            keyRingConfig: keyRingConfig, keyRingFolder: keyRingFolder);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.Contains("Verified 3 files against RELEASE.json", run.All);
        if (refusal is not null)
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains(refusal, run.All);
            Assert.DoesNotContain("Rollback guard passed", run.All);
        }
        else
        {
            Assert.Contains(credentialProtection
                ? "(required: the release declares 'credential-protection')."
                : $"Key ring: not required: release {RuntimeFixture.ReleaseName} does not declare the 'credential-protection' capability",
                run.All);
            Assert.DoesNotContain("DataProtection:KeyRingPath (the shared key ring", run.All);
            Assert.DoesNotContain("Key ring folder not found", run.All);
            Assert.Contains("Rollback guard passed", run.All);
        }
    }

    [Fact]
    public void MergedCapabilities_HaveNoEmptyOrJoinedNames()
    {
        // Commit 2's inline merge recorded [""] for a commit without a declared list
        // and would have joined two declared names into one ("a b").
        string dir = TestTempRoot.NewDirectory("ops2-merge");
        try
        {
            string none = Path.Combine(dir, "none");
            string two = Path.Combine(dir, "two");
            Directory.CreateDirectory(none);
            Directory.CreateDirectory(Path.Combine(two, "deploy"));
            File.WriteAllText(Path.Combine(two, "deploy", "release-capabilities.txt"), "service-host\r\nretention-dry-run\r\n");
            string repo = Quote(RepoRoot());

            var run = RunCommand(
                $"function Show($c) {{ '{{0}}|{{1}}' -f $c.Count, ($c -join ',') }}; " +
                $"Show (Merge-CgCapabilities -Ancestry (Get-CgCommitCapabilities -RepositoryPath {repo} -Commit '17b0ae9') -Declared (Get-CgDeclaredCapabilities -RepositoryPath {Quote(none)})); " +
                $"Show (Merge-CgCapabilities -Ancestry (Get-CgCommitCapabilities -RepositoryPath {repo} -Commit 'HEAD') -Declared (Get-CgDeclaredCapabilities -RepositoryPath {repo})); " +
                $"Show (Merge-CgCapabilities -Ancestry (Get-CgCommitCapabilities -RepositoryPath {repo} -Commit '17b0ae9') -Declared (Get-CgDeclaredCapabilities -RepositoryPath {Quote(two)}))");

            Assert.True(run.ExitCode == 0, run.All);
            Assert.Equal(
                new[] { "0|", "8|credential-protection,retention-dry-run,service-host,admin-reset,health-alerts,https-lan,path-guard,camera-seed-switch", "2|service-host,retention-dry-run" },
                run.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        finally
        {
            TestTempRoot.TryDelete(dir);
        }
    }

    [Fact]
    public void ServiceInstallAndServiceStart_AlwaysRequireTheKeyRing()
    {
        // Publish cannot produce service-host without credential-protection (0c1431c is
        // older), but the service path must not depend on that.
        using var fx = new RuntimeFixture(capable: false, runtimeRetention: false, releaseRetention: false,
            serviceHost: true, serviceConfig: true, keyRingConfig: false, keyRingFolder: false);

        var install = RunScript("Install-Services.ps1", "-RuntimeRoot", fx.Root, "-NameSuffix", TestSuffix, "-WhatIf");
        fx.WriteServicesFile("CampusGuardWeb" + TestSuffix, "CampusGuardWorker" + TestSuffix);
        var start = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        foreach (var run in new[] { install, start })
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("web.json must set DataProtection:KeyRingPath", run.All);
        }
        Assert.Contains("Mode: Windows services", start.All);
    }

    // ---- OPS-2 commit 2: Windows services -----------------------------------

    private const string TestSuffix = "-OPS2T";

    [Fact]
    public void DeclaredCapabilities_ServiceHostIsDeclared_AndUnknownNamesAreRefused()
    {
        string typo = TestTempRoot.NewDirectory("ops2-capfile");
        try
        {
            Directory.CreateDirectory(Path.Combine(typo, "deploy"));
            File.WriteAllText(Path.Combine(typo, "deploy", "release-capabilities.txt"), "# comment\r\nservice-hots\r\n");

            var repo = RunCommand($"(Get-CgDeclaredCapabilities -RepositoryPath {Quote(RepoRoot())}) -join ','");
            var refused = RunCommand($"Get-CgDeclaredCapabilities -RepositoryPath {Quote(typo)}");
            var none = RunCommand($"'[' + ((Get-CgDeclaredCapabilities -RepositoryPath {Quote(Path.Combine(typo, "deploy"))}) -join ',') + ']'");

            Assert.True(repo.ExitCode == 0, repo.All);
            Assert.Equal("service-host,admin-reset,health-alerts,https-lan,path-guard,camera-seed-switch", repo.StdOut.Trim());
            Assert.NotEqual(0, refused.ExitCode);
            Assert.Contains("unknown capability 'service-hots'", refused.All);
            Assert.True(none.ExitCode == 0, none.All);
            Assert.Equal("[]", none.StdOut.Trim());
        }
        finally
        {
            TestTempRoot.TryDelete(typo);
        }
    }

    [Fact]
    public void InstallServices_WhatIf_PrintsTheServicePlan_AndChangesNothing()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            serviceHost: true, serviceConfig: true);
        string web = "CampusGuardWeb" + TestSuffix, worker = "CampusGuardWorker" + TestSuffix;

        var run = RunScript("Install-Services.ps1", "-RuntimeRoot", fx.Root, "-NameSuffix", TestSuffix, "-WhatIf");

        Assert.True(run.ExitCode == 0, run.All);
        string release = fx.ReleaseDirectory, config = Path.Combine(fx.Root, "config", "production");
        Assert.Contains($"Web service    : {web} as NT SERVICE\\{web}, start Automatic", run.StdOut);
        Assert.Contains($"  command line : \"{release}\\Web\\CampusGuard.Web.exe\" --environment Production --runtime-config \"{config}\\web.json\"", run.StdOut);
        Assert.Contains($"Worker service : {worker} as NT SERVICE\\{worker}, start Automatic", run.StdOut);
        Assert.Contains($"  command line : \"{release}\\Worker\\CampusGuard.VisionWorker.exe\" --environment Production --runtime-config \"{config}\\worker.json\"", run.StdOut);
        Assert.Contains("Recovery       : restart after 10 s, 30 s, then every 60 s; failure count reset after 1 day; a non-zero exit code counts as a failure (failure flag 1)", run.StdOut);
        Assert.Contains($"Event Log      : source CampusGuard{TestSuffix} in the Application log", run.StdOut);
        Assert.Contains($"ACL            : {fx.Root} (runtime root: releases, config, current.txt): protected; Administrators F, SYSTEM F, NT SERVICE\\{web} RX, NT SERVICE\\{worker} RX", run.StdOut);
        Assert.Contains($"ACL            : {fx.Root}\\secrets (secrets (console hub key)): protected; Administrators F, SYSTEM F", run.StdOut);
        Assert.Contains($"ACL            : {fx.Root}\\secrets\\hubkey (service hub key file): protected; Administrators F, SYSTEM F, NT SERVICE\\{web} M, NT SERVICE\\{worker} RX", run.StdOut);
        Assert.Contains($"ACL            : {fx.Root}\\secrets\\initial-admin (first administrator password file): protected; Administrators F, SYSTEM F, NT SERVICE\\{web} M", run.StdOut);
        Assert.Contains($"ACL            : {fx.Root}\\secrets\\smtp (SMTP password file): protected; Administrators F, SYSTEM F, NT SERVICE\\{web} RX, NT SERVICE\\{worker} RX", run.StdOut);
        Assert.Contains($"ACL            : {fx.Root}\\keys (Data Protection key ring): protected; Administrators F, SYSTEM F, NT SERVICE\\{web} M, NT SERVICE\\{worker} M", run.StdOut);
        Assert.Contains($"ACL            : {fx.DataRoot}\\Data (database and evidence): protected; Administrators F, SYSTEM F, NT SERVICE\\{web} M, NT SERVICE\\{worker} M", run.StdOut);
        Assert.Contains($"ACL            : {fx.DataRoot}\\Enroll (enrollment photos): protected; Administrators F, SYSTEM F, NT SERVICE\\{web} M, NT SERVICE\\{worker} RX", run.StdOut);
        Assert.Contains($"ACL            : {fx.DataRoot}\\Logs (logs): protected; Administrators F, SYSTEM F, NT SERVICE\\{web} M, NT SERVICE\\{worker} M", run.StdOut);
        Assert.Contains("What if: Performing the operation \"Install services", run.StdOut);

        Assert.False(File.Exists(Path.Combine(fx.Root, "services.json")));
        Assert.False(Directory.Exists(Path.Combine(fx.Root, "secrets")));
        Assert.False(Directory.Exists(Path.Combine(fx.DataRoot, "Logs")));
        var services = RunCommand($"[bool](Get-CgService -Name '{web}'); [bool](Get-CgService -Name '{worker}')");
        Assert.Equal("False\r\nFalse", services.StdOut.Trim());
    }

    [Fact]
    public void InstallServices_RefusesAReleaseWithoutServiceHost()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, serviceConfig: true);

        var run = RunScript("Install-Services.ps1", "-RuntimeRoot", fx.Root, "-NameSuffix", TestSuffix, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Refusing to install: release " + RuntimeFixture.ReleaseName + " does not declare the 'service-host' capability", run.All);
    }

    [Fact]
    public void InstallServices_RefusesConfigsWithoutTheHubKeyFile()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, serviceHost: true);

        var run = RunScript("Install-Services.ps1", "-RuntimeRoot", fx.Root, "-NameSuffix", TestSuffix, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("web.json must set EventHub:SharedKeyFile", run.All);
    }

    [Fact]
    public void Start_ServiceMode_RefusesAReleaseWithoutServiceHost()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, serviceConfig: true);
        fx.WriteServicesFile("CampusGuardWeb" + TestSuffix, "CampusGuardWorker" + TestSuffix);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Refusing to start release " + RuntimeFixture.ReleaseName + " as a service", run.All);
        Assert.Contains("Uninstall-Services.ps1", run.All);
    }

    [Fact]
    public void Start_ServiceMode_RefusesWhenTheRecordedServicesDoNotExist()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            serviceHost: true, serviceConfig: true);
        fx.WriteServicesFile("CampusGuardWeb" + TestSuffix, "CampusGuardWorker" + TestSuffix);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Mode: Windows services", run.All);
        Assert.Contains("Rollback guard passed", run.All);
        Assert.Contains($"services.json names service CampusGuardWeb{TestSuffix}, which does not exist", run.All);
    }

    [Fact]
    public void UninstallAndStop_WithoutInstalledServices_ChangeNothing()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            serviceHost: true, serviceConfig: true);
        fx.WriteServicesFile("CampusGuardWeb" + TestSuffix, "CampusGuardWorker" + TestSuffix);

        var uninstall = RunScript("Uninstall-Services.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");
        var stop = RunScript("Stop-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.True(uninstall.ExitCode == 0, uninstall.All);
        Assert.Contains($"Service CampusGuardWeb{TestSuffix}: not installed", uninstall.All);
        Assert.Contains($"Event Log source CampusGuard{TestSuffix}: created by Install-Services.ps1; will be removed", uninstall.All);
        Assert.True(stop.ExitCode == 0, stop.All);
        Assert.Contains($"Service CampusGuardWorker{TestSuffix} (from services.json) does not exist", stop.All);
        Assert.True(File.Exists(Path.Combine(fx.Root, "services.json")));
    }

    // ---- OPS-2b2: administrator password reset --------------------------------

    [Fact]
    public void ResetAdminPassword_RefusesAReleaseWithoutAdminReset()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, serviceHost: true);

        var run = RunScript("Reset-AdminPassword.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Refusing: release " + RuntimeFixture.ReleaseName + " does not declare the 'admin-reset' capability", run.All);
        Assert.False(Directory.Exists(Path.Combine(fx.Root, "secrets")));
    }

    [Fact]
    public void ResetAdminPassword_WhatIf_PrintsThePlan_NeedsNoKeyRing_AndChangesNothing()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            keyRingConfig: false, keyRingFolder: false, adminReset: true);

        var run = RunScript("Reset-AdminPassword.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.True(run.ExitCode == 0, run.All);
        string webJson = Path.Combine(fx.Root, "config", "production", "web.json");
        Assert.Contains($"Release        : {RuntimeFixture.ReleaseName} (verified 3 files against RELEASE.json", run.StdOut);
        Assert.Contains($"Database       : {Path.Combine(fx.DataRoot, "Data", "facerec.db")}", run.StdOut);
        Assert.Contains("Account        : admin (an existing Admin", run.StdOut);
        Assert.Contains($"One-time file  : {fx.Root}\\secrets\\admin-reset\\admin-reset-admin-", run.StdOut);
        Assert.Contains("the password is never printed or logged", run.StdOut);
        Assert.Contains($"Command        : {fx.ReleaseDirectory}\\Web\\CampusGuard.Web.exe --reset-admin admin --reset-admin-file <file> " +
                        $"--environment Production --runtime-config {webJson}", run.StdOut);
        Assert.Contains("What if: Performing the operation \"Set a random one-time password", run.StdOut);
        Assert.False(Directory.Exists(Path.Combine(fx.Root, "secrets")));
        Assert.False(File.Exists(Path.Combine(fx.Root, "launcher.log")));
    }

    [Fact]
    public void ResetAdminPassword_RefusesWhileACampusGuardProcessRuns()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, adminReset: true);
        // Stands in for a running app: Get-CgProcesses matches its command line.
        using var standIn = Process.Start(new ProcessStartInfo("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 120 # CampusGuard.Web.dll stand-in" },
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        try
        {
            var run = RunScript("Reset-AdminPassword.ps1", "-RuntimeRoot", fx.Root);

            // PowerShell wraps error text at 120 columns.
            string unwrapped = run.All.Replace("\r", "").Replace("\n", "");
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("Refusing: CampusGuard is running (", unwrapped);
            Assert.Contains($"PID {standIn.Id} powershell.exe", unwrapped);
            Assert.Contains("Stop the dashboard and the Worker first (Stop-CampusGuard.ps1).", unwrapped);
            Assert.False(Directory.Exists(Path.Combine(fx.Root, "secrets")));
            Assert.False(File.Exists(Path.Combine(fx.Root, "launcher.log")));
        }
        finally
        {
            try { standIn.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            standIn.WaitForExit(10_000);
        }
    }

    [Fact]
    public void ResetAdminPassword_RefusesAnUnsafeUserName()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, adminReset: true);

        var run = RunScript("Reset-AdminPassword.ps1", "-RuntimeRoot", fx.Root, "-UserName", "bad name", "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("-UserName must be 1 to 64 letters, digits or . _ @ - (found 'bad name')", run.All);
    }

    // ---- OPS-2c: SMTP password file -----------------------------------------

    [Fact]
    public void SetSmtpPassword_RefusesAReleaseWithoutHealthAlerts()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, serviceHost: true, adminReset: true);

        var run = RunScript("Set-SmtpPassword.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        string unwrapped = run.All.Replace("\r", "").Replace("\n", "");
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Refusing: release " + RuntimeFixture.ReleaseName + " does not declare the 'health-alerts' capability", unwrapped);
        Assert.False(Directory.Exists(Path.Combine(fx.Root, "secrets")));
    }

    [Fact]
    public void SetSmtpPassword_WhatIf_PrintsThePlan_AndChangesNothing()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            healthAlerts: true, smtpPasswordFileConfig: true);

        var run = RunScript("Set-SmtpPassword.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.True(run.ExitCode == 0, run.All);
        string file = $"{fx.Root}\\secrets\\smtp\\smtp-password.dp";
        string webJson = Path.Combine(fx.Root, "config", "production", "web.json");
        Assert.Contains($"Release        : {RuntimeFixture.ReleaseName} (verified 3 files against RELEASE.json", run.StdOut);
        Assert.Contains($"Key ring       : {fx.Root}\\keys", run.StdOut);
        Assert.Contains($"Password file  : {file}", run.StdOut);
        Assert.DoesNotContain("(exists)", run.StdOut);
        // Console mode: the account that runs the apps (and this script) reads the file.
        Assert.Contains($"ACL            : {fx.Root}\\secrets\\smtp (SMTP password file): protected; Administrators F, SYSTEM F, " +
                        $"{Environment.UserDomainName}\\{Environment.UserName} RX", run.StdOut);
        Assert.Contains($"Command        : {fx.ReleaseDirectory}\\Web\\CampusGuard.Web.exe --set-smtp-password-file {file} " +
                        $"--environment Production --runtime-config {webJson} (password on standard input)", run.StdOut);
        Assert.Contains("web.json       : AlertSettings:Email:PasswordFile is this file", run.StdOut);
        Assert.Contains("worker.json    : AlertSettings:Email:PasswordFile is not set", run.StdOut);
        Assert.Contains("What if: Performing the operation \"Write the SMTP password, protected with the key ring\"", run.StdOut);
        Assert.False(Directory.Exists(Path.Combine(fx.Root, "secrets")));
        Assert.False(File.Exists(Path.Combine(fx.Root, "launcher.log")));
    }

    [Fact]
    public void SetSmtpPassword_RefusesAnExistingFileWithoutReplace_AndNeedsTheKeyRing()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, healthAlerts: true);
        string file = Path.Combine(fx.Root, "secrets", "smtp", "smtp-password.dp");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "enc:v1:existing");
        using var noKeyRing = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            healthAlerts: true, keyRingConfig: false, keyRingFolder: false);

        var refused = RunScript("Set-SmtpPassword.ps1", "-RuntimeRoot", fx.Root);
        var whatIf = RunScript("Set-SmtpPassword.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");
        var keyless = RunScript("Set-SmtpPassword.ps1", "-RuntimeRoot", noKeyRing.Root, "-WhatIf");

        string unwrapped = refused.All.Replace("\r", "").Replace("\n", "");
        Assert.NotEqual(0, refused.ExitCode);
        Assert.Contains($"Refusing: {file} exists. Pass -Replace to change the SMTP password.", unwrapped);
        Assert.True(whatIf.ExitCode == 0, whatIf.All);
        Assert.Contains($"Password file  : {file} (exists)", whatIf.StdOut);
        Assert.Contains("exists. Pass -Replace to change the SMTP password.", whatIf.All.Replace("\r", "").Replace("\n", ""));
        Assert.Equal("enc:v1:existing", File.ReadAllText(file));
        Assert.False(File.Exists(Path.Combine(fx.Root, "launcher.log")));
        Assert.NotEqual(0, keyless.ExitCode);
        Assert.Contains("web.json must set DataProtection:KeyRingPath", keyless.All);
    }

    // ---- OPS-2 commit 5: HTTPS on the LAN ----------------------------------------

    private const string UnknownThumbprint = "00112233445566778899AABBCCDDEEFF00112233";

    private const string LoopbackHubUrl = "http://localhost:5291/eventHub";

    private static Dictionary<string, object?> HttpsSection() => new()
    {
        ["Enabled"] = true,
        ["HostName"] = "campusguard.test",
        ["BindAddress"] = "127.0.0.1",
        ["Port"] = 5443,
        ["LoopbackHttpPort"] = 5291,
        ["CertificateThumbprint"] = UnknownThumbprint
    };

    // PowerShell wraps long error lines at the console width.
    private static string Unwrapped(PowerShellRun run) => run.All.Replace("\r", "").Replace("\n", "");

    [Theory]
    [InlineData("http://+:5297")]
    [InlineData("http://*:5297")]
    [InlineData("http://0.0.0.0:5297")]
    [InlineData("http://192.0.2.10:5297")]
    [InlineData("https://localhost:5297")]
    [InlineData("http://localhost:5297;http://192.0.2.10:5297")]
    public void Start_RefusesUrlsBeyondThisPc_OutsideHttpsMode(string urls)
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false, urls: urls);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("web.json must set Urls to a single http://localhost:<port>", Unwrapped(run));
    }

    [Fact]
    public void Start_HttpMode_SaysThisPcOnly()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.Contains("HTTP: http://localhost:5297/ (this PC only).", run.All);
        Assert.DoesNotContain("HTTPS:", run.All);
    }

    [Fact]
    public void Start_HttpsMode_RefusesAReleaseWithoutHttpsLan()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            httpsSection: HttpsSection(), eventHubUrl: LoopbackHubUrl);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Refusing release " + RuntimeFixture.ReleaseName + " in HTTPS mode: its RELEASE.json does not declare the 'https-lan' capability",
            Unwrapped(run));
        Assert.DoesNotContain("HTTPS: https://", run.All);
    }

    [Theory]
    [InlineData("http://localhost:5443/eventHub")]   // the HTTPS port
    [InlineData("http://localhost:5297/eventHub")]   // the old Urls port
    [InlineData("http://192.0.2.10:5291/eventHub")]  // not this PC
    [InlineData("https://localhost:5291/eventHub")]  // the loopback listener is plain HTTP
    public void Start_HttpsMode_RequiresTheWorkerHubOnTheLoopbackListener(string hubUrl)
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            httpsLan: true, httpsSection: HttpsSection(), eventHubUrl: hubUrl);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("worker.json BroadcastSettings:EventHubUrl must be " + LoopbackHubUrl + " in HTTPS mode", Unwrapped(run));
    }

    [Fact]
    public void Start_HttpsMode_PrintsTheListeners_AndRefusesAMissingCertificate_OnlyWhenTheWebStarts()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            httpsLan: true, httpsSection: HttpsSection(), eventHubUrl: LoopbackHubUrl);

        var run = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WhatIf");
        var workerOnly = RunScript("Start-CampusGuard.ps1", "-RuntimeRoot", fx.Root, "-WorkerOnly", "-WhatIf");

        string text = Unwrapped(run);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("HTTPS: https://campusguard.test:5443/ on 127.0.0.1:5443; loopback http://127.0.0.1:5291 for the Worker hub and /healthz only.", text);
        Assert.Contains($"HTTPS certificate {UnknownThumbprint} (web.json Https:CertificateThumbprint) not found in LocalMachine\\My", text);
        Assert.Contains("HTTPS: https://campusguard.test:5443/", workerOnly.All);
        Assert.DoesNotContain("not found in LocalMachine", Unwrapped(workerOnly));
    }

    [Fact]
    public void HttpsSettings_AreCheckedTheWayTheWebChecksThem()
    {
        var run = RunCommand(
            "function Test-One($e) { try { 'ok ' + (Get-CgHttpsSettings -WebEnvironment $e).Url } catch { 'refused ' + $_.Exception.Message } }; " +
            "$base = @{ Https__Enabled = 'true'; Https__HostName = 'campusguard.test'; Https__BindAddress = '192.0.2.10'; " +
            $"Https__CertificateThumbprint = '{UnknownThumbprint.ToLowerInvariant()}' }}; " +
            "Test-One $base; " +
            "$e = $base.Clone(); $e.Https__Port = '443'; Test-One $e; " +
            "$e = $base.Clone(); $e.Https__HostName = ''; Test-One $e; " +
            "$e = $base.Clone(); $e.Https__BindAddress = 'the-lan'; Test-One $e; " +
            "$e = $base.Clone(); $e.Https__LoopbackHttpPort = '5194'; Test-One $e; " +
            "$e = $base.Clone(); $e.Https__CertificateThumbprint = 'abc'; Test-One $e; " +
            "(Get-CgHttpsSettings -WebEnvironment $base).Thumbprint");

        Assert.True(run.ExitCode == 0, run.All);
        string[] lines = run.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(7, lines.Length);
        Assert.Equal("ok https://campusguard.test:5194/", lines[0]);
        Assert.Equal("ok https://campusguard.test/", lines[1]);
        Assert.StartsWith("refused web.json Https:HostName must be a DNS name or an IP address", lines[2]);
        Assert.StartsWith("refused web.json Https:BindAddress must be an IP address", lines[3]);
        Assert.Equal("refused web.json Https:LoopbackHttpPort must differ from Https:Port.", lines[4]);
        Assert.StartsWith("refused web.json Https:CertificateThumbprint must be", lines[5]);
        Assert.Equal(UnknownThumbprint, lines[6]);
    }

    [Fact]
    public void ServiceSid_IsTheOneWindowsComputes_BeforeTheServiceExists()
    {
        string name = "CampusGuardWeb" + TestSuffix;

        var run = RunCommand($"(Get-CgServiceSid -ServiceName '{name}').Value; (& sc.exe showsid '{name}') -join ' '");

        Assert.True(run.ExitCode == 0, run.All);
        string[] lines = run.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.StartsWith("S-1-5-80-", lines[0]);
        Assert.Contains("SERVICE SID: " + lines[0] + " ", lines[1] + " ");
    }

    [Fact]
    public void NewCertificate_WhatIf_PrintsThePlan_AndCreatesNothing()
    {
        string root = TestTempRoot.NewDirectory("ops2-newcert");
        try
        {
            var run = RunScript("New-CampusGuardCertificate.ps1", "-DnsName", "campusguard.test", "-IpAddress", "192.0.2.10",
                "-RuntimeRoot", root, "-NameSuffix", TestSuffix, "-WhatIf");

            Assert.True(run.ExitCode == 0, run.All);
            Assert.Contains("Certificate: CN=campusguard.test; SAN DNS=campusguard.test, IPAddress=192.0.2.10; Server Authentication only; CA=false", run.StdOut);
            Assert.Contains("Key        : RSA 2048, not exportable (Microsoft Software Key Storage Provider); SHA-256", run.StdOut);
            Assert.Contains("Store      : Cert:\\LocalMachine\\My", run.StdOut);
            Assert.Contains($"Key read   : NT SERVICE\\CampusGuardWeb{TestSuffix} (S-1-5-80-", run.StdOut);
            Assert.Contains("What if: Performing the operation \"Create the CampusGuard HTTPS certificate for campusguard.test\"", run.StdOut);
            Assert.False(Directory.Exists(Path.Combine(root, "certs")));
            Assert.False(File.Exists(Path.Combine(root, "launcher.log")));
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Theory]
    [InlineData(new string[0], "Give at least one -DnsName or -IpAddress")]
    [InlineData(new[] { "-DnsName", "*.kust.test" }, "-DnsName '*.kust.test' is not a host name")]
    [InlineData(new[] { "-IpAddress", "the-lan" }, "-IpAddress 'the-lan' is not an IP address")]
    [InlineData(new[] { "-IpAddress", "0.0.0.0" }, "-IpAddress '0.0.0.0' is not one address")]
    public void NewCertificate_RefusesNamesItCannotCertify(string[] names, string refusal)
    {
        string root = TestTempRoot.NewDirectory("ops2-newcert");
        try
        {
            var run = RunScript("New-CampusGuardCertificate.ps1",
                names.Concat(new[] { "-RuntimeRoot", root, "-NameSuffix", TestSuffix, "-WhatIf" }).ToArray());

            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains(refusal, Unwrapped(run));
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Theory]
    [InlineData("abc", "-Thumbprint must be the certificate's 40-character SHA-1 thumbprint.")]
    [InlineData(UnknownThumbprint, "Certificate " + UnknownThumbprint + " not found in LocalMachine\\My.")]
    public void SetCertificate_RefusesABadOrUnknownThumbprint(string thumbprint, string refusal)
    {
        string root = TestTempRoot.NewDirectory("ops2-setcert");
        try
        {
            var run = RunScript("Set-CampusGuardCertificate.ps1", "-Thumbprint", thumbprint, "-RuntimeRoot", root, "-NameSuffix", TestSuffix, "-WhatIf");

            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains(refusal, Unwrapped(run));
            Assert.False(File.Exists(Path.Combine(root, "launcher.log")));
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void Firewall_WhatIf_PlansOneDomainAndPrivateRule_ForTheWebServiceOnceInstalled_AndChangesNothing()
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            httpsLan: true, httpsSection: HttpsSection(), eventHubUrl: LoopbackHubUrl);
        string rule = "CampusGuard-Dashboard-HTTPS" + TestSuffix, web = "CampusGuardWeb" + TestSuffix;

        var console = RunScript("Set-CampusGuardFirewall.ps1", "-RuntimeRoot", fx.Root, "-NameSuffix", TestSuffix,
            "-RemoteAddress", "192.0.2.21", "-WhatIf");
        fx.WriteServicesFile(web, "CampusGuardWorker" + TestSuffix);
        var service = RunScript("Set-CampusGuardFirewall.ps1", "-RuntimeRoot", fx.Root, "-NameSuffix", TestSuffix,
            "-RemoteAddress", "192.0.2.21", "-WhatIf");
        var exists = RunCommand($"Import-Module NetSecurity; [bool](Get-NetFirewallRule -Name '{rule}' -ErrorAction SilentlyContinue)");

        foreach (var run in new[] { console, service })
        {
            Assert.True(run.ExitCode == 0, run.All);
            Assert.Contains($"Rule     : {rule} (new)", run.StdOut);
            Assert.Contains("Inbound  : TCP 5443, Allow", run.StdOut);
            Assert.Contains("Profiles : Domain, Private (never Public)", run.StdOut);
            Assert.Contains("Remote   : 192.0.2.21", run.StdOut);
            Assert.Contains("Loopback : port 5291 stays closed to the LAN", run.StdOut);
        }
        // Console mode: the port only (a release folder cannot be named); service mode: the Web service only.
        Assert.Contains("Service  : any program (console mode: no services.json).", console.StdOut);
        Assert.Contains("What if: Performing the operation \"Allow inbound TCP 5443 for any program on the Domain and Private profiles\"", console.StdOut);
        Assert.Contains($"Service  : {web} (only that service's traffic; from services.json)", service.StdOut);
        Assert.Contains($"What if: Performing the operation \"Allow inbound TCP 5443 for {web} on the Domain and Private profiles\"", service.StdOut);
        Assert.Equal("False", exists.StdOut.Trim());
        Assert.False(File.Exists(Path.Combine(fx.Root, "launcher.log")));
    }

    [Theory]
    [InlineData(new[] { "-Port", "5291" }, "Refusing: port 5291 is the loopback port")]
    [InlineData(new[] { "-RemoteAddress", "Any" }, "'Any' is never allowed")]
    [InlineData(new[] { "-RemoteAddress", "0.0.0.0/0" }, "'Any' is never allowed")]
    [InlineData(new[] { "-RemoteAddress", "192.0.2.0/abc" }, "'Any' is never allowed")]
    public void Firewall_RefusesTheLoopbackPort_AndAnyRemoteAddress(string[] arguments, string refusal)
    {
        using var fx = new RuntimeFixture(capable: true, runtimeRetention: false, releaseRetention: false,
            httpsLan: true, httpsSection: HttpsSection(), eventHubUrl: LoopbackHubUrl);

        var run = RunScript("Set-CampusGuardFirewall.ps1",
            new[] { "-RuntimeRoot", fx.Root, "-NameSuffix", TestSuffix, "-WhatIf" }.Concat(arguments).ToArray());

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(refusal, Unwrapped(run));
    }

    // ---- Per-camera settings by Id (OPS-2 commit 7, D20) ---------------------

    [Fact]
    public void WorkerJson_PerCameraSettingsById_PassReadCgConfig_AndBindBackAsTheWorkerReadsThem()
    {
        string dir = TestTempRoot.NewDirectory("ops2-byid");
        try
        {
            string path = Path.Combine(dir, "worker.json");
            File.WriteAllText(path,
                "{ \"RecognitionSettings\": { \"FaceDetectionMaxSidePx\": 1280, " +
                "\"CameraFaceDetectionMaxSidePxById\": { \"1\": 960 }, " +
                "\"AnprCameraRoiById\": { \"2\": { \"Enabled\": true, \"X\": 0.30, \"Y\": 0.28, \"W\": 0.27, \"H\": 0.30, " +
                "\"Zoom\": 3.0, \"DetectorConfidenceThreshold\": 0.35 } } } }");

            var run = RunCommand($"$f = Read-CgConfig -Path {Quote(path)}; foreach ($k in $f.Keys) {{ \"$k=$($f[$k])\" }}");

            Assert.True(run.ExitCode == 0, run.All);
            var flat = run.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split('=', 2))
                .ToDictionary(pair => pair[0], pair => pair[1]);
            Assert.Equal("960", flat["RecognitionSettings__CameraFaceDetectionMaxSidePxById__1"]);
            Assert.Equal("true", flat["RecognitionSettings__AnprCameraRoiById__2__Enabled"]);
            Assert.Contains("RecognitionSettings__AnprCameraRoiById__2__DetectorConfidenceThreshold", flat.Keys);

            // Start hands them to the Worker as environment variables, where "__" means ":".
            var settings = new CampusGuard.VisionWorker.Configuration.RecognitionSettings();
            new ConfigurationBuilder()
                .AddInMemoryCollection(flat.ToDictionary(p => p.Key.Replace("__", ":"), p => (string?)p.Value))
                .Build()
                .GetSection("RecognitionSettings")
                .Bind(settings);
            var caps = CampusGuard.VisionWorker.Pipeline.FaceDetectionSizePolicy.From(
                settings.FaceDetectionMaxSidePx, settings.CameraFaceDetectionMaxSidePx, settings.CameraFaceDetectionMaxSidePxById);
            var area = CampusGuard.VisionWorker.Pipeline.AnprCameraRoiResolver.Resolve(
                2, "ANPR [Group: Hostels]", settings.AnprCameraRoiById, settings.AnprCameraRoi);
            Assert.Empty(caps.Warnings);
            Assert.Equal(960, caps.ResolveMaxSidePx(1, "Main Gate [Group: Gates]"));
            Assert.Equal(1280, caps.ResolveMaxSidePx(2, "ANPR [Group: Hostels]"));
            Assert.NotNull(area);
            Assert.Equal(0.35, area.Region.DetectorConfidenceThreshold, 3);
            Assert.Equal(0.30, area.Region.X, 3);
        }
        finally
        {
            TestTempRoot.TryDelete(dir);
        }
    }

    [Fact]
    public void ShippedProductionWorkerJson_ScoreAndThreads_PassReadCgConfig()
    {
        // OPS-2 commit 8: console mode hands these to the Worker as environment variables
        // (invariant numbers, comments dropped); service mode reads the same file itself.
        string path = Path.Combine(RepoRoot(), "deploy", "config", "production", "worker.json");

        var run = RunCommand($"$f = Read-CgConfig -Path {Quote(path)}; foreach ($k in $f.Keys) {{ \"$k=$($f[$k])\" }}");

        Assert.True(run.ExitCode == 0, run.All);
        var flat = run.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => pair[1]);
        Assert.Equal("0.8", flat["RecognitionSettings__MinDetectionScore"]);
        Assert.Equal("2", flat["CameraSettings__MaxCvThreads"]);
        Assert.DoesNotContain(flat.Keys, k => k.Contains("_comment", StringComparison.OrdinalIgnoreCase));
    }

    // ---- Backup-LiveData (OPS-2f) -------------------------------------------

    // inConsole: the runbook's way, .\deploy\Backup-LiveData.ps1 in the operator's console,
    // whose $LASTEXITCODE is the exit code; otherwise powershell -File and the process exit code.

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Backup_ExitsZero_AfterAVerifiedCopy_ThoughRobocopyReportsFilesCopied(bool inConsole)
    {
        // Robocopy returns 1 when it copied files; before OPS-2f the console's $LASTEXITCODE
        // still held that 1 after a verified backup.
        using var fx = new BackupFixture();

        var run = fx.Run(inConsole);

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains($"Backup verified: {BackupFixture.Files.Length} files", run.StdOut);
        using (var manifest = fx.ReadManifest())
        {
            Assert.True(manifest.RootElement.GetProperty("verified").GetBoolean());
            Assert.Equal(BackupFixture.Files.Length, manifest.RootElement.GetProperty("files").GetInt32());
            Assert.Equal(0, manifest.RootElement.GetProperty("problems").GetArrayLength());
        }
        foreach (string file in BackupFixture.Files)
            Assert.Equal(File.ReadAllBytes(fx.Source(file)), File.ReadAllBytes(Path.Combine(fx.BackupDirectory(), file)));
        Assert.Contains("\"verified\":true", File.ReadAllText(Path.Combine(fx.Runtime, "launcher.log")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Backup_ExitsOne_WhenRobocopyReturnsEightOrMore(bool inConsole)
    {
        using var fx = new BackupFixture();

        // Nobody else may open this file: robocopy retries twice, 2 s apart, then fails it.
        PowerShellRun run;
        using (new FileStream(fx.Source(@"Data\facerec.db-wal"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            run = fx.Run(inConsole);

        Assert.True(run.ExitCode == 1, run.All);
        var failed = System.Text.RegularExpressions.Regex.Match(Unwrapped(run), @"robocopy failed for .+? \(exit (\d+)\)\.");
        Assert.True(failed.Success, run.All);
        Assert.True(int.Parse(failed.Groups[1].Value) >= 8, failed.Value);
        Assert.DoesNotContain("Backup verified", run.StdOut);
        Assert.False(File.Exists(Path.Combine(fx.BackupDirectory(), "BACKUP.json")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Backup_ExitsOne_WhenACopyDiffersFromItsSource_ThoughRobocopySucceeded(bool inConsole)
    {
        // Stand-in robocopy: the real one, then one copied file gains a byte, so its exit code
        // (1, files copied) says success and only the SHA-256 check can catch it.
        using var fx = new BackupFixture(
            "function robocopy { & robocopy.exe @args; if ($args[0] -like '*\\Data') { " +
            "[System.IO.File]::AppendAllText((Join-Path $args[1] 'facerec.db'), 'x') } }");

        var run = fx.Run(inConsole);

        Assert.True(run.ExitCode == 1, run.All);
        Assert.Contains(@"hash mismatch: Data\facerec.db", run.StdOut);
        Assert.Contains("Backup verification FAILED (1 problem(s)). Do not proceed.", Unwrapped(run));
        Assert.DoesNotContain("Backup verified", run.StdOut);
        using (var manifest = fx.ReadManifest())
        {
            Assert.False(manifest.RootElement.GetProperty("verified").GetBoolean());
            Assert.Equal(@"hash mismatch: Data\facerec.db",
                Assert.Single(manifest.RootElement.GetProperty("problems").EnumerateArray()).GetString());
        }
        Assert.Contains("\"verified\":false", File.ReadAllText(Path.Combine(fx.Runtime, "launcher.log")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Backup_ExitsOne_WhenItRefusesBeforeCopying(bool inConsole)
    {
        // No native command runs before this refusal: without the trap the console's
        // $LASTEXITCODE would keep the 0 the runner puts there first.
        using var fx = new BackupFixture();
        Directory.Delete(Path.Combine(fx.Live, "Enroll"), recursive: true);

        var run = fx.Run(inConsole);

        Assert.True(run.ExitCode == 1, run.All);
        Assert.Contains("Missing source folder: " + Path.Combine(fx.Live, "Enroll"), Unwrapped(run));
        Assert.Empty(Directory.GetDirectories(fx.Backups));
        Assert.False(File.Exists(Path.Combine(fx.Runtime, "launcher.log")));
    }

    private static string RetentionProbe(RuntimeFixture fx) =>
        $"$r = Get-CgRetentionSetting -WorkerEnvironment (Read-CgConfig -Path {Quote(fx.WorkerJson)}) " +
        $"-WorkerDirectory {Quote(Path.Combine(fx.ReleaseDirectory, "Worker"))}; \"$($r.Enabled)|$($r.Source)\"";

    // ---- PowerShell runner -------------------------------------------------

    private sealed record PowerShellRun(int ExitCode, string StdOut, string StdErr)
    {
        public string All => StdOut + StdErr;
    }

    private static PowerShellRun RunScript(string script, params string[] arguments) =>
        RunFile(Path.Combine(RepoRoot(), "deploy", script), arguments);

    private static PowerShellRun RunFile(string path, params string[] arguments)
    {
        var psi = NewPowerShell();
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(path);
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

    // ---- Backup fixture ----------------------------------------------------

    /// <summary>
    /// A live folder (Data + Enroll, a few dummy byte files, no images), a runtime
    /// with a key-ring folder and an empty backup root, all under TestTempRoot,
    /// plus copies of Backup-LiveData.ps1 (unchanged) and CampusGuard.Common.ps1.
    /// The copied Common.ps1 ends with a Get-CgProcesses that finds nothing: the
    /// real one matches this test host (its path contains CampusGuard) and would
    /// refuse every run; Reset-AdminPassword's test covers that refusal.
    /// </summary>
    private sealed class BackupFixture : IDisposable
    {
        public static readonly string[] Files =
        {
            @"Data\facerec.db", @"Data\facerec.db-wal", @"Data\clips\clip-1.bin", @"Enroll\1\photo-1.bin", @"keys\key-1.xml"
        };

        public BackupFixture(string? commonAppendix = null)
        {
            Root = TestTempRoot.NewDirectory("ops2-backup");
            Live = Path.Combine(Root, "live");
            Runtime = Path.Combine(Root, "runtime");
            Backups = Path.Combine(Root, "backups");
            string deploy = Path.Combine(Root, "deploy");
            Directory.CreateDirectory(deploy);
            Directory.CreateDirectory(Backups);
            for (int i = 0; i < Files.Length; i++)
            {
                string path = Source(Files[i]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, $"ops2-backup test file {i} " + new string('x', 64 * (i + 1)));
            }
            Script = Path.Combine(deploy, "Backup-LiveData.ps1");
            File.Copy(Path.Combine(RepoRoot(), "deploy", "Backup-LiveData.ps1"), Script);
            File.WriteAllText(Path.Combine(deploy, "CampusGuard.Common.ps1"),
                File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "CampusGuard.Common.ps1")) +
                "\r\nfunction Get-CgProcesses { param($Paths) @() }\r\n" +
                (commonAppendix is null ? "" : commonAppendix + "\r\n"));
        }

        public string Root { get; }
        public string Live { get; }
        public string Runtime { get; }
        public string Backups { get; }
        public string Script { get; }

        /// <summary>
        /// inConsole: one console runs the script as the runbook does, catches what it
        /// throws and prints $LASTEXITCODE, which becomes ExitCode (an earlier command's 0
        /// is put there first). Otherwise powershell -File and its process exit code.
        /// </summary>
        public PowerShellRun Run(bool inConsole)
        {
            string[] arguments = { "-LiveRoot", Live, "-BackupRoot", Backups, "-Label", "ops2t", "-RuntimeRoot", Runtime };
            if (!inConsole)
                return RunFile(Script, arguments);

            string call = "& " + Quote(Script) + " " + string.Join(" ", arguments.Select(a => a.StartsWith('-') ? a : Quote(a)));
            string command =
                "$global:LASTEXITCODE = 0\r\n" +
                "try { " + call + " | Out-Null } catch { Write-Host ('THREW: ' + $_.Exception.Message) }\r\n" +
                "Write-Host ('LASTEXITCODE=' + $LASTEXITCODE)\r\n";
            var psi = NewPowerShell();
            psi.ArgumentList.Add("-EncodedCommand");
            psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
            var run = DeployScriptTests.Run(psi);
            Assert.True(run.ExitCode == 0, run.All);
            var code = System.Text.RegularExpressions.Regex.Match(run.StdOut, @"LASTEXITCODE=(-?\d+)\r?\n");
            Assert.True(code.Success, run.All);
            return run with { ExitCode = int.Parse(code.Groups[1].Value) };
        }

        public string Source(string file) =>
            Path.Combine(file.StartsWith(@"keys\", StringComparison.Ordinal) ? Runtime : Live, file);

        public string BackupDirectory() => Assert.Single(Directory.GetDirectories(Backups));

        public JsonDocument ReadManifest() =>
            JsonDocument.Parse(File.ReadAllText(Path.Combine(BackupDirectory(), "BACKUP.json")));

        public void Dispose() => TestTempRoot.TryDelete(Root);
    }

    // ---- Runtime fixture ---------------------------------------------------

    /// <summary>
    /// A minimal runtime root: one release (two dummy executables and the
    /// Worker's appsettings.json, all hashed into RELEASE.json), current.txt,
    /// config\production\web.json + worker.json, an empty database file, an
    /// Enroll folder and a key-ring folder. Nothing in it can run. "capable" is
    /// a release from 40423fd on: credential-protection and retention-dry-run.
    /// </summary>
    private sealed class RuntimeFixture : IDisposable
    {
        public const string ReleaseName = "20261204-1200-abcdef1";

        public RuntimeFixture(bool capable, bool? runtimeRetention, bool? releaseRetention, string? releaseAppsettings = null,
            bool serviceHost = false, bool serviceConfig = false, bool keyRingConfig = true, bool keyRingFolder = true,
            bool adminReset = false, bool healthAlerts = false, bool smtpPasswordFileConfig = false,
            bool httpsLan = false, object? httpsSection = null, string urls = "http://localhost:5297", string? eventHubUrl = null)
        {
            Root = TestTempRoot.NewDirectory("ops2-runtime");
            string data = Path.Combine(Root, "run");
            string database = Path.Combine(data, "Data", "facerec.db");
            string enroll = Path.Combine(data, "Enroll");
            string keys = Path.Combine(Root, "keys");
            Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            Directory.CreateDirectory(enroll);
            if (keyRingFolder)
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
            var capabilities = new List<string>();
            if (capable)
                capabilities.AddRange(new[] { "credential-protection", "retention-dry-run" });
            if (serviceHost)
                capabilities.Add("service-host");
            if (adminReset)
                capabilities.Add("admin-reset");
            if (healthAlerts)
                capabilities.Add("health-alerts");
            if (httpsLan)
                capabilities.Add("https-lan");
            if (capabilities.Count > 0)
                manifest["capabilities"] = capabilities;
            File.WriteAllText(Path.Combine(ReleaseDirectory, "RELEASE.json"), Json(manifest));
            File.WriteAllText(Path.Combine(Root, "current.txt"), ReleaseName);

            string config = Path.Combine(Root, "config", "production");
            Directory.CreateDirectory(config);
            string hubKeyFile = Path.Combine(Root, "secrets", "hubkey", "production.hubkey.dp");
            var web = new Dictionary<string, object?>
            {
                ["Urls"] = urls,
                ["RecognitionSettings"] = new { DatabasePath = database, EnrollPath = enroll },
                ["Dashboard"] = new { DatabasePath = database }
            };
            if (keyRingConfig)
                web["DataProtection"] = new { KeyRingPath = keys };
            if (httpsSection is not null)
                web["Https"] = httpsSection;
            if (smtpPasswordFileConfig)
                web["AlertSettings"] = new { Email = new { PasswordFile = Path.Combine(Root, "secrets", "smtp", "smtp-password.dp") } };
            if (serviceConfig)
            {
                web["EventHub"] = new { SharedKeyFile = hubKeyFile };
                web["AuthSecurity"] = new { InitialAdminPasswordFolder = Path.Combine(Root, "secrets", "initial-admin") };
            }
            File.WriteAllText(Path.Combine(config, "web.json"), Json(web));
            string hubUrl = eventHubUrl ?? "http://localhost:5297/eventHub";
            var worker = new Dictionary<string, object?>
            {
                ["RecognitionSettings"] = new { DatabasePath = database, EnrollPath = enroll },
                ["BroadcastSettings"] = serviceConfig
                    ? new { EventHubUrl = hubUrl, EventHubKeyFile = (string?)hubKeyFile }
                    : new { EventHubUrl = hubUrl, EventHubKeyFile = (string?)null }
            };
            if (keyRingConfig)
                worker["DataProtection"] = new { KeyRingPath = keys };
            if (runtimeRetention is bool runtime)
                worker["Retention"] = new { Enabled = runtime, DryRun = true };
            File.WriteAllText(WorkerJson, Json(worker));
        }

        public string Root { get; }

        public string DataRoot => Path.Combine(Root, "run");

        public void WriteServicesFile(string web, string worker) =>
            File.WriteAllText(Path.Combine(Root, "services.json"), Json(new Dictionary<string, object?>
            {
                ["web"] = web,
                ["worker"] = worker,
                ["eventSource"] = "CampusGuard" + TestSuffix,
                ["eventSourceCreated"] = true,
                ["configName"] = "production",
                ["release"] = ReleaseName
            }));

        public string ReleaseDirectory => Path.Combine(Root, "releases", ReleaseName);

        public string WorkerJson => Path.Combine(Root, "config", "production", "worker.json");

        public void Dispose() => TestTempRoot.TryDelete(Root);

        private static string Json(object value) =>
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true });
    }
}
