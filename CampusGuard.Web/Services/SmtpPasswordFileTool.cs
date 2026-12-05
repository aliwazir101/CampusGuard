using CampusGuard.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;

namespace CampusGuard.Web.Services;

/// <summary>
/// OPS-2c (D8): writes the SMTP password file named by AlertSettings:Email:PasswordFile.
/// deploy\Set-SmtpPassword.ps1 runs <c>CampusGuard.Web.exe --set-smtp-password-file
/// &lt;path&gt; [--replace] --environment Production --runtime-config &lt;web.json&gt;</c>
/// and writes the password to the tool's standard input (one line). The file is
/// protected with the SEC-1 key ring ("enc:v1:"), so both apps can read it and a copy
/// of the file alone is useless; the folder ACL limits who can read it. The password
/// is never printed, logged or put into a message. The web host never starts.
/// Exit codes: 0 written, 2 refused, 1 failed.
/// </summary>
public static class SmtpPasswordFileTool
{
    public const string Argument = "--set-smtp-password-file";
    public const string ReplaceArgument = "--replace";
    public const int Succeeded = 0;
    public const int Failed = 1;
    public const int Refused = 2;

    public sealed record Outcome(int ExitCode, string Message);

    public static bool IsRequested(IReadOnlyList<string> args) =>
        args.Any(a => a.Equals(Argument, StringComparison.OrdinalIgnoreCase) ||
                      a.StartsWith(Argument + "=", StringComparison.OrdinalIgnoreCase));

    /// <summary>Program.cs entry: reads the password from <paramref name="input"/>, writes the file, prints one line.</summary>
    public static int RunFromCommandLine(IConfiguration configuration, bool isProduction, IReadOnlyList<string> args,
        TextReader input, TextWriter output, ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger("CampusGuard.SmtpPasswordFile");
        Outcome outcome;
        try
        {
            outcome = Run(configuration, isProduction, args, input);
        }
        catch (Exception ex)
        {
            outcome = new Outcome(Failed, $"Failed: {ex.GetType().Name}; nothing was written.");
        }

        output.WriteLine(outcome.Message);
        if (outcome.ExitCode == Succeeded)
            logger.LogWarning("{Message}", outcome.Message);
        else
            logger.LogError("SMTP password file not written: {Message}", outcome.Message);
        return outcome.ExitCode;
    }

    private static Outcome Run(IConfiguration configuration, bool isProduction, IReadOnlyList<string> args, TextReader input)
    {
        if (!TryReadValue(args, Argument, out string? file) || string.IsNullOrWhiteSpace(file))
            return Refuse($"usage: {Argument} <absolute path of the password file> [{ReplaceArgument}], password on standard input.");
        if (!Path.IsPathFullyQualified(file))
            return Refuse($"{Argument} must be an absolute path.");

        string path = Path.GetFullPath(file);
        bool replace = args.Any(a => a.Equals(ReplaceArgument, StringComparison.OrdinalIgnoreCase));
        if (File.Exists(path) && !replace)
            return Refuse($"{path} exists. Pass {ReplaceArgument} (Set-SmtpPassword.ps1 -Replace) to change the password.");

        string? password = input.ReadLine();
        if (string.IsNullOrEmpty(password))
            return Refuse("no password on standard input.");

        string keyRing;
        try
        {
            keyRing = CampusGuardDataProtection.ResolveKeyRingPath(configuration, isProduction);
        }
        catch (InvalidOperationException ex)
        {
            // The key ring messages name settings and folders, never secrets.
            return Refuse(ex.Message);
        }

        var services = new ServiceCollection();
        services.AddLogging();
        CampusGuardDataProtection.AddCampusGuardDataProtection(services, configuration, isProduction);
        using var provider = services.BuildServiceProvider();
        var dataProtection = provider.GetRequiredService<IDataProtectionProvider>();
        var secretFile = new ProtectedSecretFile(dataProtection, ProtectedSecretFile.SmtpPasswordPurpose);

        try
        {
            secretFile.Write(path, password, replace);
        }
        catch (IOException) when (!replace && File.Exists(path))
        {
            return Refuse($"{path} exists. Pass {ReplaceArgument} to change the password.");
        }

        if (!string.Equals(secretFile.Read(path, 1), password, StringComparison.Ordinal))
            return Fail($"{path} did not read back the password just written.");

        return new Outcome(Succeeded,
            $"SMTP password file {(replace ? "written (replaced)" : "written")}: {path} (protected with the key ring in {keyRing}).");
    }

    private static Outcome Refuse(string message) => new(Refused, "Refusing: " + message);

    private static Outcome Fail(string message) => new(Failed, "Failed: " + message);

    /// <summary><c>--name value</c> or <c>--name=value</c>; false when the value is missing or another option.</summary>
    private static bool TryReadValue(IReadOnlyList<string> args, string name, out string? value)
    {
        value = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                value = args[i][(name.Length + 1)..];
                return value.Length > 0;
            }
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return false;
                value = args[i + 1];
                return true;
            }
        }
        return false;
    }
}
