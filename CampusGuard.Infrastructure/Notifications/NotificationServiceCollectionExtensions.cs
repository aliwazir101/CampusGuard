using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Infrastructure.Notifications;

public static class NotificationServiceCollectionExtensions
{
    /// <summary>
    /// OPS-2c (D8): alert email, the outbox and health alerts, the same in both hosts.
    /// Only the Worker seeds AlertRules (<paramref name="seedAlertRules"/>): RuleKey is
    /// not unique, so two seeding hosts could create duplicate rows. The outbox sweep
    /// (<see cref="AlertRetryService"/>) is added by each host where it should run; the
    /// delivery lease keeps two sweepers from sending one row twice.
    /// </summary>
    public static IServiceCollection AddCampusGuardNotifications(
        this IServiceCollection services,
        IConfiguration configuration,
        bool seedAlertRules)
    {
        services.Configure<AlertSettings>(configuration.GetSection(AlertSettings.SectionName));
        services.AddSingleton<INotificationChannel, EmailNotificationChannel>();
        services.AddSingleton(provider => new AlertNotificationService(
            provider.GetRequiredService<ILogger<AlertNotificationService>>(),
            provider.GetRequiredService<IFaceDatabase>(),
            provider.GetRequiredService<INotificationChannel>(),
            provider.GetRequiredService<IOptions<AlertSettings>>(),
            seedAlertRules ? AlertRuleSeeding.Seed : AlertRuleSeeding.ReadOnly));
        services.AddSingleton<IHealthEventLog, WindowsHealthEventLog>();
        services.AddSingleton<HealthAlertPublisher>();
        return services;
    }
}
