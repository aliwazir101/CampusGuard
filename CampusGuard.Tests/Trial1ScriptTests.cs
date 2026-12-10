using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CampusGuard.Infrastructure.Hosting;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// TRIAL-1 Step 2: the trial scripts (deploy\trial). The configuration Install-Trial
/// writes passes the PowerShell path check, Start-CampusGuard's own checks and the
/// apps' PathGuard; the kit verifier catches a changed, missing or extra file and a
/// release without the trial capabilities; Check-Trial's counts follow the dashboard's
/// rules; every refusal happens before anything is changed. KUST folders appear only
/// as strings: nothing here opens, creates or probes them.
/// </summary>
public sealed class Trial1ScriptTests : IDisposable
{
    private readonly string _base = TestTempRoot.NewDirectory("trial1-scripts");
    private readonly List<string> _junctions = new();

    private string Root => Path.Combine(_base, "CampusGuardTrial");

    public void Dispose()
    {
        foreach (string junction in _junctions)
        {
            try { Directory.Delete(junction); } catch { }
        }
        if (Directory.Exists(_base))
        {
            foreach (string file in Directory.GetFiles(_base, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
        }
        SqliteConnection.ClearAllPools();
        TestTempRoot.TryDelete(_base);
    }

    // ---- Files -----------------------------------------------------------------

    [Fact]
    public void TrialScripts_AreAsciiWithCrlf()
    {
        string trial = Path.Combine(RepoRoot(), "deploy", "trial");
        string[] scripts = Directory.GetFiles(trial, "*.ps1");
        Assert.Contains(scripts, s => s.EndsWith("Install-Trial.ps1", StringComparison.Ordinal));
        foreach (string path in scripts)
        {
            byte[] bytes = File.ReadAllBytes(path);
            string name = Path.GetFileName(path);
            Assert.True(bytes.All(b => b < 0x80), $"{name} must be ASCII: Windows PowerShell 5.1 reads a script without a BOM as ANSI.");
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] == (byte)'\n')
                    Assert.True(i > 0 && bytes[i - 1] == (byte)'\r', $"{name}: LF without CR at byte {i}.");
            }
        }
    }

    [Fact]
    public void PublishRelease_CanBundleTheRuntime_AndRecordsIt()
    {
        string publish = File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "Publish-Release.ps1"));
        Assert.Contains("[switch]$SelfContained", publish);
        Assert.Contains("'--self-contained', $(if ($SelfContained) { 'true' } else { 'false' })", publish);
        Assert.Contains("selfContained = [bool]$SelfContained", publish);
    }

    // ---- The trial configuration -------------------------------------------------

    [Fact]
    public void TrialConfig_PassesThePathCheck_StartsChecks_AndTheAppsPathGuard()
    {
        Directory.CreateDirectory(Path.Combine(Root, "data", "Data"));
        Directory.CreateDirectory(Path.Combine(Root, "data", "Enroll"));
        Directory.CreateDirectory(Path.Combine(Root, "keys"));
        File.WriteAllBytes(Path.Combine(Root, "data", "Data", "facerec.db"), Array.Empty<byte>());
        string config = Path.Combine(Root, "config", "trial");

        var run = RunTrial(
            $"$c = New-CgTrialConfig -Root {Q(Root)} -Port 5210 -MaxCvThreads 3 -SiteName 'Test Mall'\r\n" +
            $"Write-CgTrialJson -Path {Q(Path.Combine(config, "web.json"))} -Value $c.Web\r\n" +
            $"Write-CgTrialJson -Path {Q(Path.Combine(config, "worker.json"))} -Value $c.Worker\r\n" +
            $"$w = Read-CgConfig -Path {Q(Path.Combine(config, "web.json"))}\r\n" +
            $"$k = Read-CgConfig -Path {Q(Path.Combine(config, "worker.json"))}\r\n" +
            $"'problems=' + @(Test-CgTrialPaths -Root {Q(Root)} -WebEnvironment $w -WorkerEnvironment $k).Count\r\n" +
            "$r = Test-CgRuntimeConfig -WebEnvironment $w -WorkerEnvironment $k\r\n" +
            "'port=' + $r.Port\r\n" +
            "'site=' + $w['Dashboard__SiteName']");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains("problems=0", run.StdOut);
        Assert.Contains("port=5210", run.StdOut);
        Assert.Contains("site=Test Mall", run.StdOut);

        var worker = new ConfigurationBuilder().AddJsonFile(Path.Combine(config, "worker.json")).Build();
        var web = new ConfigurationBuilder().AddJsonFile(Path.Combine(config, "web.json")).Build();
        Assert.Empty(PathGuard.Check(worker, PathGuard.HostKind.Worker, _ => null));
        Assert.Empty(PathGuard.Check(web, PathGuard.HostKind.Web, _ => null));

        // Section 4 of the brief and the owner's decisions.
        var expected = new Dictionary<string, string>
        {
            ["UsePostgres"] = "False", ["UseMockDatabase"] = "False", ["UseMockAI"] = "False", ["UseMockHardware"] = "True",
            ["AlertSettings:Email:Enabled"] = "False", ["AlertSettings:EventLogSource"] = "",
            ["CameraSettings:SeedCameraTable"] = "False", ["CameraSettings:MaxCvThreads"] = "3",
            ["RecognitionSettings:MinDetectionScore"] = "0.8", ["RecognitionSettings:TrackFusionEnabled"] = "False",
            ["RecognitionSettings:LivenessMode"] = "Log", ["RecognitionSettings:ClipsEnabled"] = "False",
            ["RecognitionSettings:SaveUnknownSnapshots"] = "True", ["RecognitionSettings:SaveMatchSnapshots"] = "True",
            ["RecognitionSettings:AnprPaddleShadowEnabled"] = "False",
            ["Retention:Enabled"] = "False", ["BroadcastSettings:EventHubUrl"] = "http://localhost:5210/eventHub",
            ["PathGuard:Root"] = Root
        };
        foreach (var (key, value) in expected)
            Assert.True(string.Equals(value, worker[key], StringComparison.OrdinalIgnoreCase), $"worker.json {key} = '{worker[key]}', expected '{value}'.");
        Assert.Equal("http://localhost:5210", web["Urls"]);
        Assert.Equal("Test Mall", web["Dashboard:SiteName"]);
        Assert.Equal("Test Mall", CampusGuard.Web.Configuration.DashboardSettings.ResolveSiteName(web));
        Assert.Equal(Path.Combine(Root, "secrets", "initial-admin"), web["AuthSecurity:InitialAdminPasswordFolder"]);
        Assert.Equal("", web["AlertSettings:EventLogSource"]);
        Assert.Equal(Path.Combine(Root, "keys"), web["DataProtection:KeyRingPath"]);
        Assert.Null(worker["BroadcastSettings:EventHubKeyFile"]);
        Assert.Null(web["EventHub:SharedKeyFile"]);
    }

    [Theory]
    [InlineData("$k['RecognitionSettings__EnrollPath'] = (Join-Path ($root + '2') 'Enroll')", "is outside the trial folder")]
    [InlineData("$k['RecognitionSettings__EnrollPath'] = 'data\\Enroll'", "must be a full path inside")]
    [InlineData("$k['DataProtection__KeyRingPath'] = 'D:\\CampusGuardRuntime\\keys'", "is outside the trial folder")]
    [InlineData("$w['AuthSecurity__InitialAdminPasswordFolder'] = (Join-Path $root '..\\secrets')", "is outside the trial folder")]
    [InlineData("$k['RecognitionSettings__DatabasePath'] = (Join-Path $root 'facerec.db')", "Logs folder beside")]
    [InlineData("$k['PathGuard__Root'] = ($root + '2')", "PathGuard:Root must be the trial folder")]
    [InlineData("$w['Urls'] = 'http://localhost:5194'", "port 5194 belongs to the KUST pilot")]
    [InlineData("$w['Urls'] = 'http://0.0.0.0:5210'", "Urls must be http://localhost:<port>")]
    [InlineData("$k['UsePostgres'] = 'true'", "UsePostgres must be false")]
    public void ThePathCheck_RefusesWhatLeavesTheFolder(string change, string refusal)
    {
        var run = RunTrial(
            $"$root = {Q(Root)}\r\n" +
            "$c = New-CgTrialConfig -Root $root -Port 5210 -MaxCvThreads 2 -SiteName 'Security trial'\r\n" +
            "$w = ConvertTo-CgEnvironment -Node ($c.Web | ConvertTo-Json -Depth 8 | ConvertFrom-Json)\r\n" +
            "$k = ConvertTo-CgEnvironment -Node ($c.Worker | ConvertTo-Json -Depth 8 | ConvertFrom-Json)\r\n" +
            "'before=' + @(Test-CgTrialPaths -Root $root -WebEnvironment $w -WorkerEnvironment $k).Count\r\n" +
            change + "\r\n" +
            "Test-CgTrialPaths -Root $root -WebEnvironment $w -WorkerEnvironment $k");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains("before=0", run.StdOut);
        Assert.Contains(refusal, run.StdOut);
    }

    [Fact]
    public void Inside_ComparesFullPaths_CaseInsensitively_WithASeparator()
    {
        var run = RunTrial(
            $"Test-CgTrialInside -Path {Q(Root + "2")} -Root {Q(Root)}\r\n" +
            $"Test-CgTrialInside -Path {Q(Root)} -Root {Q(Root)}\r\n" +
            $"Test-CgTrialInside -Path {Q(Path.Combine(Root.ToUpperInvariant(), "data"))} -Root {Q(Root)}\r\n" +
            $"Test-CgTrialInside -Path {Q(Path.Combine(Root, "data", "..", "..", "x"))} -Root {Q(Root)}");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Equal(new[] { "False", "False", "True", "False" }, Lines(run.StdOut));
    }

    // ---- The trial folder --------------------------------------------------------

    [Theory]
    [InlineData(@"D:\CampusGuardData\Trial", "KUST CampusGuard folder")]
    [InlineData(@"D:\CampusGuardRuntime", "KUST CampusGuard folder")]
    [InlineData(@"D:\", "not a whole drive")]
    [InlineData(@"CampusGuardTrial", "must be a full path")]
    public void ANewTrialFolder_IsRefused_FromTheStringAlone(string root, string refusal)
    {
        var run = RunTrial($"Test-CgTrialRootCandidate -Root {Q(root)}");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains(refusal, run.StdOut);
    }

    [Fact]
    public void ANewTrialFolder_MustBeNew_AndApartFromTheKit()
    {
        string kit = Path.Combine(_base, "kit");
        Directory.CreateDirectory(kit);
        Directory.CreateDirectory(Root);

        var run = RunTrial(
            $"'existing: ' + (@(Test-CgTrialRootCandidate -Root {Q(Root)}) -join ' | ')\r\n" +
            $"'in-kit: ' + (@(Test-CgTrialRootCandidate -Root {Q(Path.Combine(kit, "trial"))} -KitRoot {Q(kit)}) -join ' | ')\r\n" +
            $"'fresh: ' + (@(Test-CgTrialRootCandidate -Root {Q(Path.Combine(_base, "fresh"))} -KitRoot {Q(kit)}) -join ' | ')");

        Assert.True(run.ExitCode == 0, run.All);
        string[] lines = Lines(run.StdOut);
        Assert.Contains(Root + " already exists", lines.Single(l => l.StartsWith("existing: ", StringComparison.Ordinal)));
        Assert.Contains("must not be the kit folder, inside it or around it", lines.Single(l => l.StartsWith("in-kit: ", StringComparison.Ordinal)));
        // Free space depends on the test PC; a new folder apart from the kit has neither problem.
        string fresh = lines.Single(l => l.StartsWith("fresh:", StringComparison.Ordinal));
        Assert.DoesNotContain("already exists", fresh);
        Assert.DoesNotContain("kit folder", fresh);
    }

    [Fact]
    public void Junctions_AreFound_AndNeverFollowed()
    {
        string outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "a.txt"), "outside");
        Directory.CreateDirectory(Path.Combine(Root, "data"));
        File.WriteAllText(Path.Combine(Root, "data", "b.txt"), "inside");
        string link = Path.Combine(Root, "data", "link");
        CreateJunction(link, outside);

        var run = RunTrial(
            $"Find-CgTrialReparsePoints -Root {Q(Root)}\r\n" +
            $"$s = Get-CgTrialFolderStats -Root {Q(Root)}\r\n" +
            "'files=' + $s.Files");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains(link, run.StdOut);
        Assert.Contains("files=1", run.StdOut);
    }

    // ---- Kit verification ------------------------------------------------------------

    [Fact]
    public void TheKitVerifier_AcceptsAWholeKit_AndCatchesEveryChange()
    {
        string kit = Path.Combine(_base, "kit");
        FakeKit(kit, capabilities: new[] { "credential-protection", "retention-dry-run", "path-guard", "camera-seed-switch" });

        string verify = $"$k = Test-CgTrialKit -KitRoot {Q(kit)}; 'ok=' + $k.Ok; $k.Problems; 'files=' + $k.Files.Count";
        var whole = RunTrial(verify);
        Assert.True(whole.ExitCode == 0, whole.All);
        Assert.Contains("ok=True", whole.StdOut);
        Assert.Contains("files=14", whole.StdOut);

        File.AppendAllText(Path.Combine(kit, "Start-Trial.ps1"), "# changed\r\n");
        File.WriteAllText(Path.Combine(kit, "deploy", "Extra.ps1"), "# extra\r\n");
        File.AppendAllText(Path.Combine(kit, "releases", FakeRelease, "Web", "CampusGuard.Web.exe"), "x");
        var changed = RunTrial(verify);
        Assert.Contains("ok=False", changed.StdOut);
        Assert.Contains("Kit file changed or damaged: Start-Trial.ps1", changed.StdOut);
        Assert.Contains(@"Unexpected file in the kit: deploy\Extra.ps1", changed.StdOut);

        File.Delete(Path.Combine(kit, "deploy", "Extra.ps1"));
        FakeKit(Path.Combine(_base, "kit2"), capabilities: new[] { "credential-protection" });
        var incapable = RunTrial($"$k = Test-CgTrialKit -KitRoot {Q(Path.Combine(_base, "kit2"))}; 'ok=' + $k.Ok; $k.Problems");
        Assert.Contains("ok=False", incapable.StdOut);
        Assert.Contains("lacks the 'path-guard' capability", incapable.StdOut);
        Assert.Contains("lacks the 'camera-seed-switch' capability", incapable.StdOut);

        var none = RunTrial($"$k = Test-CgTrialKit -KitRoot {Q(_base)}; 'ok=' + $k.Ok; $k.Problems");
        Assert.Contains("KIT.json was not found", none.StdOut);
    }

    // ---- Refusals before any change -----------------------------------------------------

    [Fact]
    public void InstallTrial_ListsEveryProblem_AndChangesNothing()
    {
        // From the repository folder (no KIT.json), into a KUST folder, on the pilot's port.
        var run = RunFile(Path.Combine(RepoRoot(), "deploy", "trial", "Install-Trial.ps1"),
            "-TrialRoot", @"D:\CampusGuardData\Trial", "-Port", "5194", "-TurnOffSleep", "No", "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Port 5194 belongs to the KUST pilot", run.All);
        Assert.Contains("is a KUST CampusGuard folder or overlaps one", run.All);
        Assert.Contains("KIT.json was not found", run.All);
        Assert.Contains("Nothing was changed on this PC.", run.All);
        Assert.DoesNotContain("All checks passed.", run.All);
    }

    // ---- Site name (TRIAL-1b) -------------------------------------------------------------

    [Fact]
    public void InstallTrial_WritesTheSiteName_AsTheDashboardReadsIt()
    {
        // Accents and apostrophes survive: the file is written ASCII (\uXXXX), because
        // Read-CgConfig reads a file without a BOM as ANSI in Windows PowerShell 5.1.
        const string name = "Dolmen's Café & Co مال";
        string file = Path.Combine(Root, "config", "trial", "web.json");
        var run = RunTrial(
            $"$name = {Q(name)}\r\n" +
            "'problems=' + @(Test-CgTrialSiteName -SiteName $name).Count\r\n" +
            $"$c = New-CgTrialConfig -Root {Q(Root)} -Port 5210 -MaxCvThreads 2 -SiteName ('  ' + $name + '  ')\r\n" +
            $"Write-CgTrialJson -Path {Q(file)} -Value $c.Web\r\n" +
            $"$w = Read-CgConfig -Path {Q(file)}\r\n" +
            "'same=' + ($w['Dashboard__SiteName'] -ceq $name)");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains("problems=0", run.StdOut);
        Assert.Contains("same=True", run.StdOut);
        Assert.True(File.ReadAllBytes(file).All(b => b < 0x80), "web.json must be ASCII.");
        var web = new ConfigurationBuilder().AddJsonFile(file).Build();
        Assert.Equal(name, web["Dashboard:SiteName"]);
        Assert.Equal(name, CampusGuard.Web.Configuration.DashboardSettings.ResolveSiteName(web));

        // Install-Trial: default "Security trial", checked with the other checks (before
        // anything is changed), and written into web.json.
        string install = File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "trial", "Install-Trial.ps1"));
        Assert.Contains("[AllowEmptyString()][string]$SiteName = 'Security trial'", install);
        Assert.Contains("New-CgTrialConfig -Root $root -Port $Port -MaxCvThreads $threads -SiteName $SiteName", install);
        int check = install.IndexOf("Test-CgTrialSiteName -SiteName $SiteName", StringComparison.Ordinal);
        Assert.True(check > 0 && check < install.IndexOf("if ($problems.Count -gt 0)", StringComparison.Ordinal));
        Assert.Contains(".\\Install-Trial.ps1 -SiteName \"Mall name\"",
            File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "trial", "README-TRIAL.md")));
    }

    [Fact]
    public void InstallTrial_RefusesEachBadSiteName_BeforeChangingAnything()
    {
        var cases = new (string Script, string Refusal)[]
        {
            ("''", "The site name is empty."),
            ("'   '", "The site name is empty."),
            ("('x' * 41)", "The site name is 41 characters long; at most 40"),
            ("\"Mall`tOne\"", "contains a tab, a line break or another invisible control character"),
            ("\"Mall`r`nOne\"", "contains a tab, a line break or another invisible control character"),
            ("'<b>Mall</b>'", "contains < or > or a double quote"),
            ("'Mall > One'", "contains < or > or a double quote"),
            ("'Mall \"One\"'", "contains < or > or a double quote")
        };
        string install = Path.Combine(RepoRoot(), "deploy", "trial", "Install-Trial.ps1");
        var body = new StringBuilder();
        for (int i = 0; i < cases.Length; i++)
        {
            body.Append($"'=== case {i}'\r\n");
            body.Append($"try {{ & {Q(install)} -TrialRoot {Q(Root)} -Port 5210 -TurnOffSleep No -SiteName {cases[i].Script} -WhatIf *>&1 | ForEach-Object {{ [string]$_ }} }}\r\n");
            body.Append("catch { 'STOPPED: ' + $_.Exception.Message }\r\n");
        }

        var run = RunTrial(body.ToString());

        Assert.True(run.ExitCode == 0, run.All);
        string[] parts = run.StdOut.Split("=== case ");
        Assert.Equal(cases.Length + 1, parts.Length);
        for (int i = 0; i < cases.Length; i++)
        {
            string part = parts[i + 1];
            Assert.StartsWith(i.ToString(), part);
            var problem = Assert.Single(Lines(part), line => line.StartsWith("PROBLEM: The site name", StringComparison.Ordinal));
            Assert.Contains(cases[i].Refusal, problem);
            Assert.Contains("[FAIL] Site name in the dashboard menu", part);
            Assert.Contains("Nothing was changed on this PC.", part);
            Assert.DoesNotContain("All checks passed.", part);
        }
        Assert.False(Directory.Exists(Root), "A refused install created the trial folder.");
    }

    [Fact]
    public void BuildTrialKit_RefusesAKustFolder()
    {
        var run = RunFile(Path.Combine(RepoRoot(), "deploy", "trial", "Build-TrialKit.ps1"),
            "-KitPath", @"D:\CampusGuardRuntime\kit", "-WhatIf");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Refusing to build the kit in or around a KUST folder", run.All);
    }

    [Theory]
    [InlineData("Start-Trial.ps1")]
    [InlineData("Stop-Trial.ps1")]
    [InlineData("Check-Trial.ps1")]
    [InlineData("Remove-Trial.ps1")]
    public void TheOtherScripts_ActOnlyOnATrialFolder(string script)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "keep.txt"), "not a trial");

        var run = RunFile(Path.Combine(RepoRoot(), "deploy", "trial", script), "-TrialRoot", Root);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("is not a CampusGuard trial folder (no trial.json)", run.All);
        Assert.True(File.Exists(Path.Combine(Root, "keep.txt")));
    }

    [Theory]
    [InlineData("Start-Trial.ps1", @"D:\CampusGuardRuntime")]
    [InlineData("Stop-Trial.ps1", @"D:\CampusGuardData\Data")]
    [InlineData("Check-Trial.ps1", @"D:\CampusGuardDevelopment\LiveRun")]
    [InlineData("Remove-Trial.ps1", @"D:\CampusGuardRuntime")]
    [InlineData("Remove-Trial.ps1", @"D:\")]
    public void EveryTrialScript_RefusesAKustFolder_FromThePathAlone(string script, string root)
    {
        var run = RunFile(Path.Combine(RepoRoot(), "deploy", "trial", script), "-TrialRoot", root);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(root.Length <= 3 ? "is a whole drive" : "is a KUST CampusGuard folder or overlaps one", run.All);
    }

    // ---- Remove-Trial ----------------------------------------------------------------------

    [Fact]
    public void RemoveTrial_DeletesTheWholeFolder_NeverFollowsALink_AndWritesTheConfirmation()
    {
        FakeTrialFolder();
        string outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "outside the trial folder");
        CreateJunction(Path.Combine(Root, "data", "link"), outside);
        string receipts = Path.Combine(_base, "receipts");
        Directory.CreateDirectory(receipts);

        var run = RunFile(Path.Combine(RepoRoot(), "deploy", "trial", "Remove-Trial.ps1"),
            "-TrialRoot", Root, "-ReceiptFolder", receipts, "-TypedConfirmation", "DELETE");

        if (!Elevated())
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("needs PowerShell opened as administrator", run.All);
            Assert.True(File.Exists(Path.Combine(Root, "trial.json")));
            return;
        }
        Assert.True(run.ExitCode == 0, run.All);
        Assert.False(Directory.Exists(Root), "The trial folder is still there.");
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")), "The junction was followed.");
        string receiptFile = Assert.Single(Directory.GetFiles(receipts));
        Assert.Matches(@"CampusGuard-trial-removal-\d{8}-\d{6}\.txt$", receiptFile);
        string receipt = File.ReadAllText(receiptFile);
        Assert.Contains("CampusGuard trial - deletion confirmation", receipt);
        Assert.Contains("Computer:        " + Environment.MachineName, receipt);
        Assert.Contains("Folder deleted:  " + Root, receipt);
        Assert.Contains("Files deleted:   6\r\n", receipt);
        Assert.Contains("Folder still exists:                 no", receipt);
        Assert.Contains("CampusGuard trial programs running:  none", receipt);
        Assert.Contains("Power settings:  Not changed by the trial.", receipt);
        Assert.DoesNotContain("synthetic-person", receipt);
        Assert.Contains("CampusGuard trial - deletion confirmation", run.StdOut);
    }

    [Fact]
    public void RemoveTrial_WithoutTheTypedWord_DeletesNothing()
    {
        FakeTrialFolder();
        string receipts = Path.Combine(_base, "receipts");
        Directory.CreateDirectory(receipts);

        var run = RunFile(Path.Combine(RepoRoot(), "deploy", "trial", "Remove-Trial.ps1"),
            "-TrialRoot", Root, "-ReceiptFolder", receipts, "-TypedConfirmation", "delete");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(Elevated() ? "Cancelled. Nothing was deleted." : "needs PowerShell opened as administrator", run.All);
        Assert.Equal(6, Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetFiles(receipts));
    }

    [Fact]
    public void RemoveTrial_RefusesAConfirmationFolderInsideTheTrialFolder()
    {
        FakeTrialFolder();

        var run = RunFile(Path.Combine(RepoRoot(), "deploy", "trial", "Remove-Trial.ps1"),
            "-TrialRoot", Root, "-ReceiptFolder", Path.Combine(Root, "data"), "-TypedConfirmation", "DELETE");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(Elevated() ? "must be saved outside the trial folder" : "needs PowerShell opened as administrator", run.All);
        Assert.Equal(6, Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Length);
    }

    // ---- Power settings --------------------------------------------------------------------

    [Fact]
    public void Powercfg_CurrentAcAndDcIndexes_AreTheLastTwoValues()
    {
        var run = RunTrial(
            "$lines = @('Power Setting GUID: 29f6c1db-86da-48c5-9fdb-f2b67b1f44da  (Sleep after)',\r\n" +
            "  '    Minimum Possible Setting: 0x00000000', '    Maximum Possible Setting: 0xffffffff',\r\n" +
            "  '    Possible Settings increment: 0x00000001', '    Possible Settings units: Seconds',\r\n" +
            "  '  Current AC Power Setting Index: 0x00000708', '  Current DC Power Setting Index: 0x00000384')\r\n" +
            "$v = ConvertFrom-CgTrialPowercfg -Lines $lines\r\n" +
            "\"$($v.Ac)|$($v.Dc)\"");

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains("1800|900", run.StdOut);
    }

    // ---- Check-Trial's counts ---------------------------------------------------------------

    [Fact]
    public void DatabaseCounts_FollowTheDashboardRules_AndReadOnlyCounts()
    {
        string database = Path.Combine(Root, "data", "Data", "facerec.db");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        using (new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, database)) { }
        SqliteConnection.ClearAllPools();

        DateTime now = DateTime.UtcNow;
        string today = DateTime.SpecifyKind(DateTime.Today.AddHours(12), DateTimeKind.Local).ToUniversalTime().ToString("o");
        string yesterday = DateTime.SpecifyKind(DateTime.Today.AddHours(-12), DateTimeKind.Local).ToUniversalTime().ToString("o");
        long people, withFaces;
        using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            connection.Open();
            people = Scalar(connection, "SELECT COUNT(*) FROM Persons");
            withFaces = Scalar(connection, "SELECT COUNT(DISTINCT p.PersonId) FROM FaceProfiles p JOIN FaceEmbeddings e ON e.ProfileId = p.Id");
            Execute(connection,
                "INSERT INTO Persons (RegistrationNo, Name, PersonType, CampusId, DepartmentId, ValidFrom, ValidTo, CreatedUtc) VALUES ('T1-1', 'Trial One', 'Visitor', 1, 1, $now, $now, $now);" +
                "INSERT INTO Persons (RegistrationNo, Name, PersonType, CampusId, DepartmentId, ValidFrom, ValidTo, CreatedUtc) VALUES ('T1-2', 'Trial Two', 'Visitor', 1, 1, $now, $now, $now);" +
                "INSERT INTO FaceProfiles (PersonId, EnrollQualityScore, CreatedUtc) VALUES ((SELECT Id FROM Persons WHERE RegistrationNo = 'T1-1'), 1, $now);" +
                "INSERT INTO FaceEmbeddings (ProfileId, ModelId, SourceFile, FileSha256, Embedding, CreatedUtc) VALUES (last_insert_rowid(), 1, 'synthetic', 'x', x'00', $now);" +
                "INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose) VALUES ('Trial cam A', 'trial1-test-no-camera', 1, 0, 'Entry', 'Face');" +
                "INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose) VALUES ('Trial cam B', 'trial1-test-no-camera', 1, 0, 'Entry', 'Face');" +
                "INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose) VALUES ('Trial cam C', 'trial1-test-no-camera', 0, 0, 'Entry', 'Face');" +
                "INSERT INTO DeviceHealth (DeviceId, DeviceType, IsOnline, LastSeenUtc) VALUES ('Trial cam A', 'Camera', 1, $now);" +
                "INSERT INTO DeviceHealth (DeviceId, DeviceType, IsOnline, LastSeenUtc) VALUES ('Trial cam B', 'Camera', 0, $now);" +
                "INSERT INTO DeviceHealth (DeviceId, DeviceType, IsOnline, LastSeenUtc) VALUES ('__service:vision-worker__', 'Service', 1, $now);",
                ("$now", now.ToString("o")));
            string pid = "(SELECT Id FROM Persons WHERE RegistrationNo = 'T1-1')";
            string log = "INSERT INTO AccessLogs (TimestampUtc, PersonId, CameraId, Similarity, IsMatch, Direction, Decision, Category, IsSimulated) VALUES ";
            Execute(connection,
                log + $"($today, {pid}, 'Trial cam A', 0.9, 1, 'Entry', 'Allow', 'Normal', 0);" +
                log + $"($today, {pid}, 'Trial cam A', 0.9, 1, 'Entry', 'Allow', 'Normal', 0);" +
                log + "($today, NULL, 'Trial cam A', 0.2, 0, 'Entry', 'Review', 'Normal', 0);" +
                log + "($today, NULL, 'Trial cam A', 0.6, 0, 'Entry', 'Review', 'CoverageIncomplete', 0);" +
                log + $"($today, {pid}, 'Trial cam A', 0.9, 1, 'Entry', 'Allow', 'Normal', 1);" +
                log + $"($yesterday, {pid}, 'Trial cam A', 0.9, 1, 'Entry', 'Allow', 'Normal', 0);" +
                log + "($yesterday, NULL, 'Trial cam A', 0.2, 0, 'Entry', 'Review', 'Normal', 0);",
                ("$today", today), ("$yesterday", yesterday));
        }
        SqliteConnection.ClearAllPools();

        var run = RunTrial($"Get-CgTrialDatabaseCounts -Database {Q(database)} -SqliteDll {Q(SqliteDll())} | ConvertTo-Json -Compress");

        Assert.True(run.ExitCode == 0, run.All);
        using var json = JsonDocument.Parse(run.StdOut.Trim());
        var counts = json.RootElement;
        Assert.Equal(1, counts.GetProperty("camerasOnline").GetInt32());
        Assert.Equal(2, counts.GetProperty("camerasEnabled").GetInt32());
        Assert.Equal(people + 2, counts.GetProperty("people").GetInt32());
        Assert.Equal(withFaces + 1, counts.GetProperty("peopleWithFaces").GetInt32());
        Assert.Equal(2, counts.GetProperty("recognisedToday").GetInt32());
        Assert.Equal(1, counts.GetProperty("unknownToday").GetInt32());
        Assert.Equal(now.ToString("o"), counts.GetProperty("workerHeartbeatUtc").GetString());
        Assert.DoesNotContain("trial1-test-no-camera", run.All);
        Assert.DoesNotContain("Trial One", run.All);
    }

    // ---- Helpers ------------------------------------------------------------------------------

    private const string FakeRelease = "20261210-1200-abcdef1";

    private static bool? _elevated;

    private static bool Elevated()
    {
        _elevated ??= RunTrial("Test-CgElevated").StdOut.Trim() == "True";
        return _elevated.Value;
    }

    private void FakeTrialFolder()
    {
        // Six synthetic text files, one read-only; nothing that looks like data.
        var files = new Dictionary<string, string>
        {
            [@"data\Data\facerec.db"] = "synthetic, not a database",
            [@"data\Enroll\synthetic-person\photo.txt"] = "synthetic",
            [@"data\Logs\web-20261210.log"] = "synthetic log",
            [@"secrets\initial-admin\note.txt"] = "synthetic"
        };
        foreach (var (path, text) in files)
        {
            string full = Path.Combine(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        File.SetAttributes(Path.Combine(Root, @"data\Logs\web-20261210.log"), FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(Root, "trial.json"), JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["product"] = "CampusGuardTrial", ["state"] = "installed", ["root"] = Root, ["port"] = 5210,
            ["release"] = FakeRelease, ["commit"] = "abcdef1"
        }));
        File.WriteAllText(Path.Combine(Root, "power-settings.json"), JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["scheme"] = "381b4222-f694-41f0-9685-ff5bb260df2e", ["standbyAcSeconds"] = 1800, ["hibernateAcSeconds"] = null,
            ["changed"] = false
        }));
    }

    private static void FakeKit(string kit, string[] capabilities)
    {
        string release = Path.Combine(kit, "releases", FakeRelease);
        var releaseFiles = new Dictionary<string, byte[]>
        {
            [@"Web\CampusGuard.Web.exe"] = Encoding.ASCII.GetBytes("web"),
            [@"Worker\CampusGuard.VisionWorker.exe"] = Encoding.ASCII.GetBytes("worker")
        };
        foreach (var (path, bytes) in releaseFiles)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(release, path))!);
            File.WriteAllBytes(Path.Combine(release, path), bytes);
        }
        string commit = "abcdef1" + new string('0', 33);
        File.WriteAllText(Path.Combine(release, "RELEASE.json"), JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = FakeRelease,
            ["commit"] = commit,
            ["capabilities"] = capabilities,
            ["files"] = releaseFiles.Select(f => new Dictionary<string, object>
            {
                ["path"] = f.Key, ["size"] = f.Value.Length, ["sha256"] = Sha256(f.Value)
            }).ToList()
        }));

        var listed = new List<string>
        {
            "CampusGuard.Trial.ps1", "Install-Trial.ps1", "Start-Trial.ps1", "Stop-Trial.ps1", "Check-Trial.ps1",
            "Remove-Trial.ps1", "README-TRIAL.md"
        };
        listed.AddRange(new[] { "CampusGuard.Common.ps1", "Start-CampusGuard.ps1", "Stop-CampusGuard.ps1", "Send-CtrlC.ps1",
            "New-KeyRing.ps1", "New-HubKey.ps1", "Test-Release.ps1" }.Select(f => @"deploy\" + f));
        Directory.CreateDirectory(Path.Combine(kit, "deploy"));
        foreach (string file in listed)
            File.WriteAllText(Path.Combine(kit, file), $"# {file}\r\n");
        listed.Add($@"releases\{FakeRelease}\RELEASE.json");
        File.WriteAllText(Path.Combine(kit, "KIT.json"), JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["product"] = "CampusGuardTrialKit",
            ["commit"] = commit,
            ["release"] = FakeRelease,
            ["files"] = listed.Select(f => new Dictionary<string, object>
            {
                ["path"] = f, ["size"] = new FileInfo(Path.Combine(kit, f)).Length, ["sha256"] = Sha256(File.ReadAllBytes(Path.Combine(kit, f)))
            }).ToList()
        }));
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, string Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private static string SqliteDll()
    {
        string? dll = Directory.GetFiles(AppContext.BaseDirectory, "e_sqlite3.dll", SearchOption.AllDirectories)
            .FirstOrDefault(p => p.Contains("win-x64", StringComparison.OrdinalIgnoreCase));
        Assert.True(dll is not null, "e_sqlite3.dll (win-x64) is missing from the test output.");
        return dll!;
    }

    private void CreateJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "/d", "/c", "mklink", "/J", link, target })
            psi.ArgumentList.Add(argument);
        using var process = Process.Start(psi)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000) && process.ExitCode == 0, "mklink /J failed.");
        _junctions.Add(link);
    }

    private static string[] Lines(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Q(string value) => "'" + value.Replace("'", "''") + "'";

    private sealed record PowerShellRun(int ExitCode, string StdOut, string StdErr)
    {
        public string All => StdOut + StdErr;
    }

    private static PowerShellRun RunTrial(string body)
    {
        string script =
            "$ErrorActionPreference = 'Stop'\r\n" +
            "$ProgressPreference = 'SilentlyContinue'\r\n" +
            ". " + Q(Path.Combine(RepoRoot(), "deploy", "trial", "CampusGuard.Trial.ps1")) + "\r\n" +
            body;
        var psi = NewPowerShell();
        psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        return Run(psi);
    }

    private static PowerShellRun RunFile(string path, params string[] arguments)
    {
        var psi = NewPowerShell();
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(path);
        foreach (string argument in arguments)
            psi.ArgumentList.Add(argument);
        return Run(psi);
    }

    private static ProcessStartInfo NewPowerShell()
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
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

    private static string RepoRoot() => Ops2ServiceHostingTests.RepoRoot();
}
