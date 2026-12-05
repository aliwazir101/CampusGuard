using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.ServiceProcess;
using CampusGuard.Infrastructure.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2 commit 2: after a fatal error the Worker and the Web must exit with a
/// non-zero code, so the service manager's restart actions run (failure flag 1);
/// a stop someone asked for keeps exit code 0, so a stopped service stays stopped.
/// The in-process tests prove the host hook; the process tests start the real
/// executables from their bin folders against TestTempRoot paths, with mock
/// hardware and cameras disabled, and make them fail before any camera or the
/// network is used.
/// </summary>
public sealed class Ops2ExitCodeTests
{
    // ---- The host hook -----------------------------------------------------

    [Fact]
    public async Task FaultedBackgroundService_StopsTheHost_WithExitCode1()
    {
        int processExitCodeBefore = Environment.ExitCode;
        int? observed = null;
        using IHost host = BuildHost(services => services.AddHostedService<FailingService>());
        HostFaultExitCode.Attach(host.Services, code => observed = code);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await host.RunAsync(timeout.Token);

        Assert.False(timeout.IsCancellationRequested, "The faulted service did not stop the host.");
        Assert.Equal(HostFaultExitCode.FaultExitCode, observed);
        // The generic host stops gracefully and would leave the process exit code alone.
        Assert.Equal(processExitCodeBefore, Environment.ExitCode);
    }

    [Fact]
    public async Task RequestedStop_KeepsExitCode0()
    {
        int? observed = null;
        using IHost host = BuildHost(services => services.AddHostedService<WaitingService>());
        HostFaultExitCode.Attach(host.Services, code => observed = code);

        await host.StartAsync();
        await host.StopAsync();

        Assert.Null(observed);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task UnderTheServiceManager_AFault_ReportsServiceExitCode1_AndARequestedStopReports0()
    {
        var faultedLifetime = new FakeServiceLifetime();
        using (IHost host = BuildHost(services =>
               {
                   services.AddSingleton<IHostLifetime>(faultedLifetime);
                   services.AddHostedService<FailingService>();
               }))
        {
            HostFaultExitCode.Attach(host.Services, _ => { });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await host.RunAsync(timeout.Token);
            Assert.False(timeout.IsCancellationRequested, "The faulted service did not stop the host.");
        }

        var stoppedLifetime = new FakeServiceLifetime();
        using (IHost host = BuildHost(services =>
               {
                   services.AddSingleton<IHostLifetime>(stoppedLifetime);
                   services.AddHostedService<WaitingService>();
               }))
        {
            HostFaultExitCode.Attach(host.Services, _ => { });
            await host.StartAsync();
            await host.StopAsync();
        }

        Assert.Equal(HostFaultExitCode.FaultExitCode, faultedLifetime.ExitCode);
        Assert.Equal(0, stoppedLifetime.ExitCode);
    }

    [Fact]
    public void BothApps_AttachTheHook_ReadTheRuntimeConfig_AndTheWebAnswersHealthz()
    {
        string root = Ops2ServiceHostingTests.RepoRoot();
        string worker = File.ReadAllText(Path.Combine(root, "CampusGuard.VisionWorker", "Program.cs"));
        string web = File.ReadAllText(Path.Combine(root, "CampusGuard.Web", "Program.cs"));

        foreach (string program in new[] { worker, web })
        {
            Assert.Contains("RuntimeConfigFile.TryAdd(", program);
            Assert.Contains("HostFaultExitCode.Attach(", program);
            Assert.Contains("Environment.ExitCode = CampusGuard.Infrastructure.Hosting.HostFaultExitCode.FaultExitCode;", program);
        }
        Assert.Contains("builder.Services.AddWindowsService(", web);
        Assert.Contains("app.MapGet(\"/healthz\"", web);
        Assert.Contains("AddWindowsService(", worker);
    }

    // ---- The real executables ----------------------------------------------

    [Fact]
    public void Worker_FatalStartupError_ExitsWithCode1()
    {
        string root = TestTempRoot.NewDirectory("ops2-worker-fatal");
        try
        {
            var data = ScratchData(root);
            // Production refuses a key ring folder that does not exist (SEC-1): a
            // fatal error inside the Worker's try block, before the host is built.
            var run = RunApp(AppExecutable("CampusGuard.VisionWorker"),
                WorkerArguments(data, keyRing: Path.Combine(root, "keys-missing")));

            Assert.True(run.ExitCode == 1, $"exit code {run.ExitCode}\n{run.Output}");
            string log = ReadLogs(root);
            Assert.Contains("Application terminated unexpectedly", log);
            Assert.Contains("key-ring folder does not exist", log);
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void Worker_RefusedRuntimeConfig_ExitsWithCode1_WithoutEchoingTheValue()
    {
        string root = TestTempRoot.NewDirectory("ops2-worker-config");
        try
        {
            var data = ScratchData(root);
            string config = Path.Combine(root, "worker.json");
            File.WriteAllText(config, """{ "BroadcastSettings": { "EventHubKey": "do-not-echo-this-value" } }""");

            var run = RunApp(AppExecutable("CampusGuard.VisionWorker"),
                new[] { "--runtime-config", config }.Concat(WorkerArguments(data, data.KeyRing)).ToArray());

            Assert.True(run.ExitCode == 1, $"exit code {run.ExitCode}\n{run.Output}");
            Assert.Contains("Refusing to start", run.StdErr);
            Assert.Contains("BroadcastSettings:EventHubKey", run.StdErr);
            Assert.DoesNotContain("do-not-echo-this-value", run.Output);
            Assert.False(Directory.Exists(Path.Combine(root, "Logs")), "The Worker must stop before it logs or opens anything.");
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void Web_HostCannotStart_ExitsWithCode1()
    {
        string root = TestTempRoot.NewDirectory("ops2-web-fatal");
        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            var data = ScratchData(root);
            blocker.Start();
            int port = ((IPEndPoint)blocker.LocalEndpoint).Port;

            // Kestrel cannot bind the taken port: a fatal error after the host was built.
            var run = RunApp(AppExecutable("CampusGuard.Web"), WebArguments(data, port));

            Assert.True(run.ExitCode == 1, $"exit code {run.ExitCode}\n{run.Output}");
            Assert.Contains("CampusGuard Web stopped on a fatal error", run.StdErr);
        }
        finally
        {
            blocker.Stop();
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public void Web_RefusedRuntimeConfig_ExitsWithCode1_WithoutEchoingTheValue()
    {
        string root = TestTempRoot.NewDirectory("ops2-web-config");
        try
        {
            var data = ScratchData(root);
            string config = Path.Combine(root, "web.json");
            File.WriteAllText(config, """{ "EventHub": { "SharedKey": "do-not-echo-this-value" } }""");

            var run = RunApp(AppExecutable("CampusGuard.Web"),
                new[] { "--runtime-config", config }.Concat(WebArguments(data, port: 9)).ToArray());

            Assert.True(run.ExitCode == 1, $"exit code {run.ExitCode}\n{run.Output}");
            Assert.Contains("Refusing to start", run.StdErr);
            Assert.Contains("EventHub:SharedKey", run.StdErr);
            Assert.DoesNotContain("do-not-echo-this-value", run.Output);
            Assert.False(Directory.Exists(Path.Combine(root, "Logs")), "The Web must stop before it logs or opens anything.");
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    // ---- Hosts ---------------------------------------------------------------

    private static IHost BuildHost(Action<IServiceCollection> configure)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        configure(builder.Services);
        return builder.Build();
    }

    private sealed class FailingService : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(50, stoppingToken);
            throw new InvalidOperationException("Simulated fatal error in a background service.");
        }
    }

    private sealed class WaitingService : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
            Task.Delay(Timeout.Infinite, stoppingToken);
    }

    /// <summary>Stands in for WindowsServiceLifetime, which is a ServiceBase too.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class FakeServiceLifetime : ServiceBase, IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // ---- Processes -----------------------------------------------------------

    private sealed record ScratchPaths(string Database, string Enroll, string KeyRing, string Secrets);

    internal sealed record AppRun(int ExitCode, string StdOut, string StdErr)
    {
        public string Output => StdOut + StdErr;
    }

    private static ScratchPaths ScratchData(string root)
    {
        var paths = new ScratchPaths(
            Path.Combine(root, "Data", "facerec.db"),
            Path.Combine(root, "Enroll"),
            Path.Combine(root, "Keys"),
            Path.Combine(root, "Secrets"));
        Directory.CreateDirectory(Path.GetDirectoryName(paths.Database)!);
        Directory.CreateDirectory(paths.Enroll);
        Directory.CreateDirectory(paths.KeyRing);
        return paths;
    }

    // The /verify skill's scratch overrides: no camera (the appsettings seed is
    // disabled and not a device), mock hardware and AI, no email, no retention,
    // an unreachable hub.
    private static string[] WorkerArguments(ScratchPaths data, string keyRing) => new[]
    {
        "--environment", "Production",
        $"--RecognitionSettings:DatabasePath={data.Database}",
        $"--RecognitionSettings:EnrollPath={data.Enroll}",
        $"--DataProtection:KeyRingPath={keyRing}",
        "--BroadcastSettings:EventHubUrl=http://127.0.0.1:9/eventHub",
        "--UseMockAI=true", "--UseMockHardware=true", "--UseMockDatabase=false", "--UsePostgres=false",
        "--AlertSettings:Email:Enabled=false", "--Retention:Enabled=false",
        "--MultiCamera:Cameras:0:Enabled=false", "--MultiCamera:Cameras:0:Source=verify-no-camera",
        "--CameraSettings:Enabled=false", "--CameraSettings:Source=verify-no-camera"
    };

    private static string[] WebArguments(ScratchPaths data, int port) => new[]
    {
        "--contentRoot", Path.Combine(Ops2ServiceHostingTests.RepoRoot(), "CampusGuard.Web"),
        "--environment", "Development",
        "--urls", $"http://127.0.0.1:{port}",
        $"--RecognitionSettings:DatabasePath={data.Database}",
        $"--RecognitionSettings:EnrollPath={data.Enroll}",
        $"--Dashboard:DatabasePath={data.Database}", "--Dashboard:ShowDemoPanels=false",
        $"--DataProtection:KeyRingPath={data.KeyRing}",
        $"--AuthSecurity:InitialAdminPasswordFolder={data.Secrets}",
        "--UseMockHardware=true", "--UseMockDatabase=false", "--UsePostgres=false", "--UseMockSimulator=false",
        "--AlertSettings:Email:Enabled=false"
    };

    internal static string AppExecutable(string project)
    {
        // Tests run from <repo>\CampusGuard.Tests\bin\<configuration>\<tfm>\; the apps
        // are built next to it in their own bin folders.
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string tfm = testOutput.Name;
        string configuration = testOutput.Parent!.Name;
        string exe = Path.Combine(Ops2ServiceHostingTests.RepoRoot(), project, "bin", configuration, tfm, project + ".exe");
        Assert.True(File.Exists(exe), $"Build the solution first: {exe} is missing.");
        return exe;
    }

    internal static AppRun RunApp(string executable, string[] arguments)
    {
        var psi = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
            psi.ArgumentList.Add(argument);
        // Like Start-CgChild: nothing inherited may override the arguments.
        foreach (string name in psi.Environment.Keys.ToList())
        {
            if (name.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("DOTNET_ENVIRONMENT", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("CAMPUSGUARD_LOG_DIR", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("URLS", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("__", StringComparison.Ordinal))
            {
                psi.Environment.Remove(name);
            }
        }

        using var process = Process.Start(psi)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            Assert.Fail($"{Path.GetFileName(executable)} did not exit within 120 s.");
        }
        process.WaitForExit();
        return new AppRun(process.ExitCode, stdout.Result, stderr.Result);
    }

    internal static string ReadLogs(string root)
    {
        string logs = Path.Combine(root, "Logs");
        if (!Directory.Exists(logs))
            return "";
        return string.Join("\n", Directory.GetFiles(logs).Select(path =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }));
    }
}
