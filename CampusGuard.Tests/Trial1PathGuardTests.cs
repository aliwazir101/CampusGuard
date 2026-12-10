using System.Diagnostics;
using CampusGuard.Infrastructure.Hosting;
using Microsoft.Extensions.Configuration;

namespace CampusGuard.Tests;

/// <summary>
/// TRIAL-1: PathGuard:Root. With the setting, the Worker and the Web refuse to start
/// when a path they would use resolves outside the root (configured, derived from
/// the database path, or the log-folder override), when a path is relative, when a
/// junction sits between the root and a path, or with Postgres. Without the setting
/// nothing changes. The process tests point the apps at a scratch sibling folder,
/// never at real data.
/// </summary>
public sealed class Trial1PathGuardTests : IDisposable
{
    private readonly string _base = TestTempRoot.NewDirectory("trial1-guard");
    private string Root => Path.Combine(_base, "CampusGuardTrial");

    public Trial1PathGuardTests()
    {
        Directory.CreateDirectory(Root);
    }

    public void Dispose()
    {
        foreach (string junction in _junctions)
        {
            try { Directory.Delete(junction); } catch { }
        }
        TestTempRoot.TryDelete(_base);
    }

    private readonly List<string> _junctions = new();

    // ---- Off ---------------------------------------------------------------

    [Fact]
    public void WithoutTheSetting_NothingIsChecked()
    {
        var config = Config(new Dictionary<string, string?>
        {
            ["RecognitionSettings:DatabasePath"] = @"D:\CampusGuardData\Data\facerec.db",
            ["UsePostgres"] = "true"
        });

        Assert.Empty(PathGuard.Check(config, PathGuard.HostKind.Worker, NoEnvironment));
        Assert.Empty(PathGuard.Check(config, PathGuard.HostKind.Web, NoEnvironment));
    }

    // ---- Inside ------------------------------------------------------------

    [Fact]
    public void TheTrialLayout_Passes_ForBothApps()
    {
        Assert.Empty(PathGuard.Check(Config(WorkerLayout()), PathGuard.HostKind.Worker, NoEnvironment));
        Assert.Empty(PathGuard.Check(Config(WebLayout()), PathGuard.HostKind.Web, NoEnvironment));
    }

    [Fact]
    public void RootCase_AndTrailingSeparator_DoNotMatter()
    {
        var values = WorkerLayout();
        values[PathGuard.RootSetting] = Root.ToUpperInvariant() + Path.DirectorySeparatorChar;
        Assert.Empty(PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment));
    }

    // ---- Outside -----------------------------------------------------------

    [Theory]
    [InlineData("Worker")]
    [InlineData("Web")]
    public void TheRepositoryAppsettings_PointAtKustData_AndAreRefused(string app)
    {
        // The shipped defaults (D:\CampusGuardData\...) with only the guard switched on.
        string project = app == "Worker" ? "CampusGuard.VisionWorker" : "CampusGuard.Web";
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(Ops2ServiceHostingTests.RepoRoot(), project, "appsettings.json"), optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?> { [PathGuard.RootSetting] = Root })
            .Build();

        var problems = PathGuard.Check(config, app == "Worker" ? PathGuard.HostKind.Worker : PathGuard.HostKind.Web, NoEnvironment);

        Assert.Contains(problems, p => p.StartsWith("RecognitionSettings:DatabasePath resolves to", StringComparison.Ordinal) &&
                                      p.Contains("outside PathGuard:Root", StringComparison.Ordinal));
    }

    [Fact]
    public void ASiblingFolder_WithTheRootAsPrefix_IsOutside()
    {
        var values = WorkerLayout();
        values["RecognitionSettings:DatabasePath"] = Path.Combine(Root + "2", "data", "Data", "facerec.db");

        var problems = PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment);

        Assert.Contains(problems, p => p.StartsWith("RecognitionSettings:DatabasePath resolves to " + Root + "2", StringComparison.Ordinal));
        Assert.False(PathGuard.IsInside(Root + "2", Root));
        Assert.False(PathGuard.IsInside(Root, Root));
        Assert.True(PathGuard.IsInside(Path.Combine(Root.ToUpperInvariant(), "x"), Root));
    }

    [Fact]
    public void DotDot_ThatLeavesTheRoot_IsOutside()
    {
        var values = WorkerLayout();
        values["RecognitionSettings:EnrollPath"] = Path.Combine(Root, "data", "..", "..", "Enroll");

        var problems = PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment);

        Assert.Contains(problems, p => p.StartsWith("RecognitionSettings:EnrollPath resolves to " + Path.Combine(_base, "Enroll"), StringComparison.Ordinal));
    }

    [Fact]
    public void ARelativePath_IsRefused()
    {
        var values = WorkerLayout();
        values["DataProtection:KeyRingPath"] = @"keys\data-protection";

        var problems = PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment);

        Assert.Contains(problems, p => p.StartsWith("DataProtection:KeyRingPath must be an absolute path", StringComparison.Ordinal));
    }

    [Fact]
    public void AMissingDrive_FallsBackToProgramData_WhichIsOutside()
    {
        char missing = Enumerable.Range('G', 'Z' - 'G' + 1).Select(c => (char)c)
            .First(c => !Directory.Exists(c + @":\"));
        var values = WorkerLayout();
        values["RecognitionSettings:DatabasePath"] = missing + @":\CampusGuardTrial\data\Data\facerec-" + Guid.NewGuid().ToString("N") + ".db";

        var problems = PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment);

        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.Contains(problems, p => p.StartsWith("RecognitionSettings:DatabasePath resolves to " + programData, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TheDatabaseDirectlyInTheRoot_PutsTheLogsOutside()
    {
        // DiagnosticLogPath writes Logs beside the database's folder: <root>\..\Logs here.
        var values = WorkerLayout();
        values["RecognitionSettings:DatabasePath"] = Path.Combine(Root, "facerec.db");

        var problems = PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment);

        Assert.Contains(problems, p => p.StartsWith("the Logs folder beside RecognitionSettings:DatabasePath resolves to " + Path.Combine(_base, "Logs"), StringComparison.Ordinal));
    }

    [Fact]
    public void TheLogFolderOverride_IsChecked()
    {
        string outside = Path.Combine(_base, "elsewhere-logs");
        var problems = PathGuard.Check(Config(WorkerLayout()), PathGuard.HostKind.Worker,
            name => name == PathGuard.LogDirectoryVariable ? outside : null);

        Assert.Contains(problems, p => p.StartsWith("the CAMPUSGUARD_LOG_DIR environment variable resolves to " + outside, StringComparison.Ordinal));
        Assert.Empty(PathGuard.Check(Config(WorkerLayout()), PathGuard.HostKind.Worker,
            name => name == PathGuard.LogDirectoryVariable ? Path.Combine(Root, "data", "Logs") : null));
    }

    [Fact]
    public void OptionalFiles_AreCheckedWhenSet()
    {
        var values = WebLayout();
        values["EventHub:SharedKeyFile"] = Path.Combine(_base, "hub.key");
        values["AlertSettings:Email:PasswordFile"] = Path.Combine(_base, "smtp.dp");
        values["Dashboard:SnapshotsPath"] = Path.Combine(_base, "unknown");

        var problems = PathGuard.Check(Config(values), PathGuard.HostKind.Web, NoEnvironment);

        Assert.Contains(problems, p => p.StartsWith("EventHub:SharedKeyFile resolves to", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("AlertSettings:Email:PasswordFile resolves to", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Dashboard:SnapshotsPath resolves to", StringComparison.Ordinal));
    }

    [Fact]
    public void RequiredSettings_MustBeSet()
    {
        var worker = WorkerLayout();
        worker.Remove("RecognitionSettings:EnrollPath");
        worker.Remove("DataProtection:KeyRingPath");
        var web = WebLayout();
        web.Remove("AuthSecurity:InitialAdminPasswordFolder");
        web.Remove("Dashboard:DatabasePath");

        var workerProblems = PathGuard.Check(Config(worker), PathGuard.HostKind.Worker, NoEnvironment);
        var webProblems = PathGuard.Check(Config(web), PathGuard.HostKind.Web, NoEnvironment);

        Assert.Contains("RecognitionSettings:EnrollPath must be set when PathGuard:Root is on.", workerProblems);
        Assert.Contains("DataProtection:KeyRingPath must be set when PathGuard:Root is on.", workerProblems);
        Assert.Contains("AuthSecurity:InitialAdminPasswordFolder must be set when PathGuard:Root is on.", webProblems);
        Assert.Contains("Dashboard:DatabasePath must be set when PathGuard:Root is on.", webProblems);
    }

    [Fact]
    public void Postgres_IsRefused()
    {
        var values = WorkerLayout();
        values["UsePostgres"] = "true";

        Assert.Contains(PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment),
            p => p.StartsWith("UsePostgres must be false", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("drive")]
    [InlineData("missing")]
    public void ABadRoot_IsRefused(string kind)
    {
        var values = WorkerLayout();
        values[PathGuard.RootSetting] = kind switch
        {
            "relative" => "CampusGuardTrial",
            "drive" => Path.GetPathRoot(Root)!,
            _ => Path.Combine(_base, "not-there")
        };

        var problem = Assert.Single(PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment));
        Assert.StartsWith("PathGuard:Root", problem);
    }

    [Fact]
    public void AJunctionInsideTheRoot_IsRefused()
    {
        // The junction's target is a scratch folder beside the root, never real data.
        string target = Path.Combine(_base, "junction-target");
        Directory.CreateDirectory(Path.Combine(target, "Data"));
        string junction = Path.Combine(Root, "data");
        CreateJunction(junction, target);

        var problems = PathGuard.Check(Config(WorkerLayout()), PathGuard.HostKind.Worker, NoEnvironment);

        Assert.Contains(problems, p => p.Contains(junction + " is a junction or symbolic link", StringComparison.Ordinal));
    }

    [Fact]
    public void TheRootItself_AsAJunction_IsRefused()
    {
        string target = Path.Combine(_base, "root-target");
        Directory.CreateDirectory(target);
        string root = Path.Combine(_base, "root-junction");
        CreateJunction(root, target);
        var values = WorkerLayout();
        values[PathGuard.RootSetting] = root;

        var problem = Assert.Single(PathGuard.Check(Config(values), PathGuard.HostKind.Worker, NoEnvironment));
        Assert.Contains("junction or symbolic link", problem);
    }

    // ---- The real executables ----------------------------------------------

    [Fact]
    public void Worker_RefusesAPathOutsideTheRoot_BeforeItLogsOrOpensAnything()
    {
        string sibling = Root + "2";
        var run = Ops2ExitCodeTests.RunApp(Ops2ExitCodeTests.AppExecutable("CampusGuard.VisionWorker"), new[]
        {
            "--environment", "Production",
            $"--PathGuard:Root={Root}",
            $"--RecognitionSettings:DatabasePath={Path.Combine(sibling, "data", "Data", "facerec.db")}",
            $"--RecognitionSettings:EnrollPath={Path.Combine(Root, "data", "Enroll")}",
            $"--DataProtection:KeyRingPath={Path.Combine(Root, "keys", "data-protection")}",
            "--BroadcastSettings:EventHubUrl=http://127.0.0.1:9/eventHub",
            "--UseMockAI=true", "--UseMockHardware=true", "--UseMockDatabase=false", "--UsePostgres=false",
            "--AlertSettings:Email:Enabled=false", "--Retention:Enabled=false",
            "--CameraSettings:SeedCameraTable=false"
        });

        Assert.True(run.ExitCode == 1, $"exit code {run.ExitCode}\n{run.Output}");
        Assert.Contains("Refusing to start (PathGuard)", run.StdErr);
        Assert.Contains("RecognitionSettings:DatabasePath resolves to", run.StdErr);
        Assert.False(Directory.Exists(sibling), "The Worker created the outside folder.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(Root));
    }

    [Fact]
    public void Web_RefusesAPathOutsideTheRoot_BeforeItLogsOrOpensAnything()
    {
        string sibling = Root + "2";
        var run = Ops2ExitCodeTests.RunApp(Ops2ExitCodeTests.AppExecutable("CampusGuard.Web"), new[]
        {
            "--contentRoot", Path.Combine(Ops2ServiceHostingTests.RepoRoot(), "CampusGuard.Web"),
            "--environment", "Production",
            "--urls", "http://127.0.0.1:9",
            $"--PathGuard:Root={Root}",
            $"--RecognitionSettings:DatabasePath={Path.Combine(Root, "data", "Data", "facerec.db")}",
            $"--Dashboard:DatabasePath={Path.Combine(Root, "data", "Data", "facerec.db")}",
            $"--DataProtection:KeyRingPath={Path.Combine(Root, "keys", "data-protection")}",
            $"--AuthSecurity:InitialAdminPasswordFolder={Path.Combine(sibling, "secrets")}",
            "--UseMockHardware=true", "--UseMockDatabase=false", "--UsePostgres=false", "--UseMockSimulator=false",
            "--AlertSettings:Email:Enabled=false"
        });

        Assert.True(run.ExitCode == 1, $"exit code {run.ExitCode}\n{run.Output}");
        Assert.Contains("Refusing to start (PathGuard)", run.StdErr);
        Assert.Contains("AuthSecurity:InitialAdminPasswordFolder resolves to", run.StdErr);
        Assert.False(Directory.Exists(sibling), "The Web created the outside folder.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(Root));
    }

    // ---- Helpers -------------------------------------------------------------

    private static string? NoEnvironment(string name) => null;

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    // The layout Install-Trial.ps1 writes.
    private Dictionary<string, string?> WorkerLayout() => new()
    {
        [PathGuard.RootSetting] = Root,
        ["RecognitionSettings:DatabasePath"] = Path.Combine(Root, "data", "Data", "facerec.db"),
        ["RecognitionSettings:EnrollPath"] = Path.Combine(Root, "data", "Enroll"),
        ["DataProtection:KeyRingPath"] = Path.Combine(Root, "keys", "data-protection"),
        ["UsePostgres"] = "false"
    };

    private Dictionary<string, string?> WebLayout()
    {
        var values = WorkerLayout();
        values.Remove("RecognitionSettings:EnrollPath");
        values["Dashboard:DatabasePath"] = Path.Combine(Root, "data", "Data", "facerec.db");
        values["AuthSecurity:InitialAdminPasswordFolder"] = Path.Combine(Root, "secrets", "initial-admin");
        return values;
    }

    private void CreateJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[] { "/d", "/c", "mklink", "/J", link, target })
            psi.ArgumentList.Add(argument);
        using var process = Process.Start(psi)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000) && process.ExitCode == 0, "mklink /J failed.");
        _junctions.Add(link);
    }
}
