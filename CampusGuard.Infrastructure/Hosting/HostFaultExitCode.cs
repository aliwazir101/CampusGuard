using System.ServiceProcess;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Infrastructure.Hosting;

/// <summary>
/// OPS-2: a host that stops because a <see cref="BackgroundService"/> failed must end
/// with a non-zero exit code. The generic host stops GRACEFULLY in that case
/// (BackgroundServiceExceptionBehavior.StopHost) and the process would exit with 0; as
/// a Windows service it would report SERVICE_STOPPED with exit code 0, and the service
/// manager runs its restart actions only for a non-zero code (failure flag 1) or a
/// crash. A stop someone asked for (service stop, Ctrl+C) keeps exit code 0, so the
/// service manager never restarts a service an operator stopped.
/// </summary>
public static class HostFaultExitCode
{
    public const int FaultExitCode = 1;

    /// <summary>Call after Build(), before Run(). Sets <see cref="Environment.ExitCode"/>.</summary>
    public static void Attach(IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        Attach(host.Services, code => Environment.ExitCode = code);
    }

    /// <summary>
    /// Registers the check on ApplicationStopping. <paramref name="setProcessExitCode"/>
    /// receives <see cref="FaultExitCode"/> when any background service has faulted by
    /// then; a <see cref="ServiceBase"/> host lifetime (the Windows service lifetime) gets
    /// the same code as its service exit code.
    /// </summary>
    public static void Attach(IServiceProvider services, Action<int> setProcessExitCode)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(setProcessExitCode);

        var lifetime = services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Register(() => OnStopping(services, setProcessExitCode));
    }

    private static void OnStopping(IServiceProvider services, Action<int> setProcessExitCode)
    {
        try
        {
            // Resolved now, not at Attach: the host constructed them when it started.
            string[] faulted = services.GetServices<IHostedService>()
                .OfType<BackgroundService>()
                .Where(service => service.ExecuteTask?.IsFaulted == true)
                .Select(service => service.GetType().Name)
                .ToArray();
            if (faulted.Length == 0)
                return;

            setProcessExitCode(FaultExitCode);
            if (OperatingSystem.IsWindows() && services.GetService<IHostLifetime>() is ServiceBase service)
                service.ExitCode = FaultExitCode;

            services.GetService<ILoggerFactory>()?.CreateLogger("CampusGuard.Hosting").LogCritical(
                "{Services} failed and stopped the host; exiting with code {ExitCode} so the service manager restarts it.",
                string.Join(", ", faulted), FaultExitCode);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The provider is already gone: nothing to inspect.
        }
    }
}
