using System.Net;
using System.Net.Mail;
using CampusGuard.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Infrastructure.Notifications;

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
    private readonly IDataProtectionProvider? _dataProtection;

    public EmailNotificationChannel(
        IOptions<AlertSettings> options,
        ILogger<EmailNotificationChannel> logger,
        IDataProtectionProvider? dataProtection = null)
    {
        _settings = options.Value.Email;
        _logger = logger;
        _dataProtection = dataProtection;

        if (_settings.Enabled && string.IsNullOrWhiteSpace(_settings.PasswordFile) &&
            !string.IsNullOrEmpty(_settings.Password))
            _logger.LogWarning(
                "AlertSettings:Email:Password is set in plain configuration. In production use " +
                "AlertSettings:Email:PasswordFile (deploy\\Set-SmtpPassword.ps1).");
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
            {
                var (password, passwordError) = ResolvePassword();
                if (passwordError != null)
                    return (false, passwordError);
                client.Credentials = new NetworkCredential(_settings.Username, password);
            }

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

    // OPS-2c: the protected password file is read at each send, so a password set
    // with deploy\Set-SmtpPassword.ps1 applies without a restart. The error names the
    // setting and the exception type, never the value. A delivery that fails here is
    // retried (transient), so fixing the file lets queued alerts go out.
    private (string Password, string? Error) ResolvePassword()
    {
        if (string.IsNullOrWhiteSpace(_settings.PasswordFile))
            return (_settings.Password, null);

        if (_dataProtection == null)
            return ("", "SMTP password file is configured but this host has no Data Protection key ring.");

        try
        {
            var file = new ProtectedSecretFile(_dataProtection, ProtectedSecretFile.SmtpPasswordPurpose);
            return (file.Read(_settings.PasswordFile, 1), null);
        }
        catch (Exception ex)
        {
            return ("", $"SMTP password file (AlertSettings:Email:PasswordFile) could not be read: {ex.GetType().Name}.");
        }
    }
}
