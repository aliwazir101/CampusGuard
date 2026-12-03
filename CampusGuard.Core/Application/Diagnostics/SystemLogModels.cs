using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CampusGuard.Core.Application.Diagnostics;

public sealed record SystemLogEntry(
    DateTime TimestampUtc,
    string Level,
    string Service,
    string Source,
    string Device,
    string Message,
    string Details,
    string FileName,
    int LineNumber)
{
    public string SearchText => string.Join(" ", new[]
    {
        Level, Service, Source, Device, Message, Details, FileName
    });

    public string ShortSource
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Source)) return "Application";
            int index = Source.LastIndexOf('.');
            return index >= 0 && index < Source.Length - 1 ? Source[(index + 1)..] : Source;
        }
    }
}

public sealed record SystemLogReadResult(
    IReadOnlyList<SystemLogEntry> Entries,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Errors,
    DateTime ReadUtc);

/// <summary>
/// Parses both CampusGuard's structured file format and the legacy
/// Serilog/console formats already present on deployed worker machines.
/// Every emitted field is redacted before it leaves this class.
/// </summary>
public static partial class SystemLogParser
{
    private static readonly Regex StructuredHeader = new(
        @"^(?<timestamp>\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2}|\s+[+-]\d{2}:\d{2})?)\s+\[(?<level>VRB|DBG|INF|WRN|ERR|FTL|TRC|TRACE|DEBUG|INFORMATION|WARNING|ERROR|CRITICAL)\]\s*(?<text>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex LegacyTimeHeader = new(
        @"^\[(?<time>\d{2}:\d{2}:\d{2}(?:\.\d+)?)\s+(?<level>VRB|DBG|INF|WRN|ERR|FTL|TRC|TRACE|DEBUG|INFORMATION|WARNING|ERROR|CRITICAL)\]\s*(?<text>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex RtspCredentials = new(
        @"(?i)\b(rtsp|rtsps|http|https)://([^\s:/@]+):([^\s@/]+)@",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ConnectionSecret = new(
        @"(?i)\b(Password|Pwd|User\s*Id|Uid|ApiKey|Api-Key|Secret|SharedKey|AccessToken|RefreshToken)\s*=\s*([^;\s,]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BearerToken = new(
        @"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex JsonSecret = new(
        "(?i)\\\"(password|pwd|secret|sharedKey|apiKey|accessToken|refreshToken)\\\"\\s*:\\s*\\\"[^\\\"]*\\\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<SystemLogEntry> Parse(
        string content,
        string fileName,
        DateTime? fallbackDateUtc = null)
    {
        if (string.IsNullOrEmpty(content)) return Array.Empty<SystemLogEntry>();

        string serviceFromFile = ServiceFromFileName(fileName);
        DateTime baseDate = fallbackDateUtc?.Date ?? DateFromFileName(fileName) ?? DateTime.UtcNow.Date;
        var entries = new List<SystemLogEntry>();
        PendingEntry? pending = null;

        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd();
            if (TryReadHeader(line, baseDate, out var timestampUtc, out var level, out var body))
            {
                Flush(entries, pending, fileName);
                pending = CreatePending(timestampUtc, level, serviceFromFile, body, i + 1);
                continue;
            }

            if (pending is not null && !string.IsNullOrWhiteSpace(line))
                pending.DetailLines.Add(line);
        }

        Flush(entries, pending, fileName);
        return entries;
    }

    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        string redacted = RtspCredentials.Replace(value, "$1://***:***@");
        redacted = ConnectionSecret.Replace(redacted, "$1=***");
        redacted = BearerToken.Replace(redacted, "Bearer ***");
        redacted = JsonSecret.Replace(redacted, match =>
        {
            string key = match.Groups[1].Value;
            return $"\"{key}\":\"***\"";
        });
        return redacted;
    }

    public static string NormalizeLevel(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "TRC" or "TRACE" or "VRB" or "VERBOSE" => "Trace",
        "DBG" or "DEBUG" => "Debug",
        "INF" or "INFORMATION" or "INFO" => "Information",
        "WRN" or "WARNING" or "WARN" => "Warning",
        "ERR" or "ERROR" => "Error",
        "FTL" or "FATAL" or "CRITICAL" or "CRT" => "Critical",
        _ => "Information"
    };

    public static IReadOnlyList<SystemLogEntry> Filter(
        IEnumerable<SystemLogEntry> entries,
        DateTime fromUtc,
        DateTime toUtc,
        string level,
        string service,
        string source,
        string device,
        string search)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return entries
            .Where(entry => entry.TimestampUtc >= fromUtc && entry.TimestampUtc <= toUtc)
            .Where(entry => string.IsNullOrWhiteSpace(level) || string.Equals(entry.Level, level, StringComparison.OrdinalIgnoreCase))
            .Where(entry => string.IsNullOrWhiteSpace(service) || string.Equals(entry.Service, service, StringComparison.OrdinalIgnoreCase))
            .Where(entry => string.IsNullOrWhiteSpace(source) || string.Equals(entry.Source, source, StringComparison.OrdinalIgnoreCase))
            .Where(entry => string.IsNullOrWhiteSpace(device) || string.Equals(entry.Device, device, StringComparison.OrdinalIgnoreCase))
            .Where(entry => string.IsNullOrWhiteSpace(search) || entry.SearchText.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.TimestampUtc)
            .ThenByDescending(entry => entry.LineNumber)
            .ToList();
    }

    private static bool TryReadHeader(
        string line,
        DateTime baseDate,
        out DateTime timestampUtc,
        out string level,
        out string body)
    {
        var structured = StructuredHeader.Match(line.TrimStart('\uFEFF'));
        if (structured.Success)
        {
            if (!DateTimeOffset.TryParse(
                    structured.Groups["timestamp"].Value,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                    out var timestamp))
            {
                timestamp = new DateTimeOffset(baseDate, TimeSpan.Zero);
            }

            timestampUtc = timestamp.UtcDateTime;
            level = NormalizeLevel(structured.Groups["level"].Value);
            body = structured.Groups["text"].Value;
            return true;
        }

        var legacy = LegacyTimeHeader.Match(line.TrimStart('\uFEFF'));
        if (legacy.Success && TimeSpan.TryParse(legacy.Groups["time"].Value, CultureInfo.InvariantCulture, out var time))
        {
            timestampUtc = DateTime.SpecifyKind(baseDate.Add(time), DateTimeKind.Utc);
            level = NormalizeLevel(legacy.Groups["level"].Value);
            body = legacy.Groups["text"].Value;
            return true;
        }

        timestampUtc = default;
        level = string.Empty;
        body = string.Empty;
        return false;
    }

    private static PendingEntry CreatePending(
        DateTime timestampUtc,
        string level,
        string serviceFromFile,
        string rawBody,
        int lineNumber)
    {
        string body = rawBody.Trim();
        var tokens = new List<string>();
        while (TryTakeLeadingBracketToken(ref body, out var token) && tokens.Count < 4)
            tokens.Add(token);

        string service = serviceFromFile;
        string source = string.Empty;
        string device = string.Empty;

        if (tokens.Count > 0 && IsServiceToken(tokens[0]))
        {
            service = CanonicalService(tokens[0]);
            tokens.RemoveAt(0);
        }

        // After the optional service token, a fully qualified logger category is
        // always the source. Remove it before evaluating any device token so a
        // category such as CampusGuard.VisionWorker.CameraWorker can never be
        // mistaken for a camera merely because its class name contains "Camera".
        if (tokens.Count > 0 && LooksLikeSource(tokens[0]))
        {
            source = tokens[0];
            tokens.RemoveAt(0);
        }

        if (tokens.Count > 0 && LooksLikeDevice(tokens[0]))
        {
            device = tokens[0];
            tokens.RemoveAt(0);
        }

        if (string.IsNullOrWhiteSpace(source) && tokens.Count > 0)
        {
            source = tokens[0];
            tokens.RemoveAt(0);
        }

        if (string.IsNullOrWhiteSpace(device) && tokens.Count > 0)
            device = tokens[0];

        if (string.IsNullOrWhiteSpace(source))
            source = service == "VisionWorker" ? "Worker" : "Application";

        return new PendingEntry(timestampUtc, level, service, source, device, body, lineNumber);
    }

    private static bool TryTakeLeadingBracketToken(ref string text, out string token)
    {
        token = string.Empty;
        string candidate = text.TrimStart();
        if (candidate.Length < 2 || candidate[0] != '[') return false;

        int depth = 0;
        for (int i = 0; i < candidate.Length; i++)
        {
            if (candidate[i] == '[') depth++;
            else if (candidate[i] == ']')
            {
                depth--;
                if (depth == 0)
                {
                    token = candidate[1..i].Trim();
                    text = candidate[(i + 1)..].TrimStart();
                    return true;
                }
            }
        }

        return false;
    }

    private static bool LooksLikeSource(string value) =>
        value.StartsWith("CampusGuard.", StringComparison.OrdinalIgnoreCase) ||
        (value.Contains('.') &&
         !value.Contains(' ') &&
         !value.Contains("Group:", StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeDevice(string value)
    {
        if (LooksLikeSource(value)) return false;

        return value.Contains("Group:", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("Bldg:", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("Floor:", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("Camera", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("Cam_", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("Rfid_", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("Door_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsServiceToken(string value) =>
        value.Equals("Web", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("CampusGuard.Web", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("VisionWorker", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Worker", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("CampusGuard.VisionWorker", StringComparison.OrdinalIgnoreCase);

    private static string CanonicalService(string value) =>
        value.Contains("Worker", StringComparison.OrdinalIgnoreCase) ? "VisionWorker" : "Web";

    private static string ServiceFromFileName(string fileName)
    {
        string name = Path.GetFileName(fileName);
        if (name.StartsWith("worker-", StringComparison.OrdinalIgnoreCase)) return "VisionWorker";
        if (name.StartsWith("web-", StringComparison.OrdinalIgnoreCase)) return "Web";
        return "Application";
    }

    private static DateTime? DateFromFileName(string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        var match = Regex.Match(name, @"(?<date>\d{8})$");
        if (!match.Success) return null;
        if (!DateTime.TryParseExact(
                match.Groups["date"].Value,
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
        {
            return null;
        }

        // A yyyyMMdd log filename denotes a calendar date, not a local instant.
        // Construct midnight UTC explicitly so behavior is independent of the
        // host machine time zone (for example UTC+05:00 on Pakistan deployments).
        return new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Utc);
    }

    private static void Flush(List<SystemLogEntry> entries, PendingEntry? pending, string fileName)
    {
        if (pending is null) return;

        string details = pending.DetailLines.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, pending.DetailLines);

        entries.Add(new SystemLogEntry(
            pending.TimestampUtc,
            pending.Level,
            Redact(pending.Service),
            Redact(pending.Source),
            Redact(pending.Device),
            Redact(pending.Message),
            Redact(details),
            Path.GetFileName(fileName),
            pending.LineNumber));
    }

    private sealed class PendingEntry(
        DateTime timestampUtc,
        string level,
        string service,
        string source,
        string device,
        string message,
        int lineNumber)
    {
        public DateTime TimestampUtc { get; } = timestampUtc;
        public string Level { get; } = level;
        public string Service { get; } = service;
        public string Source { get; } = source;
        public string Device { get; } = device;
        public string Message { get; } = message;
        public int LineNumber { get; } = lineNumber;
        public List<string> DetailLines { get; } = new();
    }
}
