using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Notifications;

/// <summary>
/// A delivery channel for alert notifications. Email ships first;
/// WhatsApp/SMS slot in behind this same interface once a provider
/// decision is made (REQUIREMENTS.md Feature 1, out-of-scope note).
/// </summary>
public interface INotificationChannel
{
    string Name { get; }
    bool IsConfigured { get; }
    Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body);
}

/// <summary>
/// SMTP email channel. Uses the BCL SmtpClient deliberately: at pilot
/// volume (a handful of throttled alerts per day) it is entirely
/// adequate and avoids a new package dependency. If volume ever grows,
/// swap the internals for MailKit behind the same interface.
/// </summary>
public class EmailNotificationChannel : INotificationChannel
{
    private readonly EmailChannelSettings _settings;
    private readonly ILogger<EmailNotificationChannel> _logger;

    public EmailNotificationChannel(IOptions<AlertSettings> options, ILogger<EmailNotificationChannel> logger)
    {
        _settings = options.Value.Email;
        _logger = logger;
    }

    public string Name => "Email";

    public bool IsConfigured =>
        _settings.Enabled &&
        !string.IsNullOrWhiteSpace(_settings.SmtpHost) &&
        !string.IsNullOrWhiteSpace(_settings.From);

    public async Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body)
    {
        if (!IsConfigured)
            return (false, "Email channel is not configured (AlertSettings:Email in appsettings).");

        if (string.IsNullOrWhiteSpace(recipients))
            return (false, "No recipients configured for this rule.");

        try
        {
            using var client = new SmtpClient(_settings.SmtpHost, _settings.SmtpPort)
            {
                EnableSsl = _settings.UseSsl
            };

            if (!string.IsNullOrWhiteSpace(_settings.Username))
                client.Credentials = new NetworkCredential(_settings.Username, _settings.Password);

            using var message = new MailMessage
            {
                From = new MailAddress(_settings.From, "CampusGuard AI"),
                Subject = "[CampusGuard] " + subject,
                Body = body
            };

            foreach (var r in recipients.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                message.To.Add(r.Trim());

            if (message.To.Count == 0)
                return (false, "No valid recipient addresses.");

            await client.SendMailAsync(message);
            return (true, null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Email send failed: {Error}", ex.Message);
            return (false, ex.Message);
        }
    }
}
