using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace CampusGuard.Infrastructure.Hosting;

/// <summary>
/// OPS-2 (D3): the apps read their deployment settings from the runtime config file
/// named by <c>--runtime-config &lt;file&gt;</c> (web.json / worker.json under
/// <c>&lt;RuntimeRoot&gt;\config\&lt;name&gt;</c>). Windows services get their settings this
/// way: a service has no launcher to build its environment, and the service's registry
/// key is readable by local users, so no settings go there.
/// <para>
/// The file is added LAST, so it wins over appsettings, environment variables and the
/// command line. It refuses exactly what <c>deploy\CampusGuard.Common.ps1</c>
/// (<c>Read-CgConfig</c>) refuses: secrets never live in config files. Keys that start
/// with '_' are documentation and are ignored; a key containing ':' (the .NET section
/// separator) is refused. Error messages name keys and the file, never values.
/// </para>
/// </summary>
public static class RuntimeConfigFile
{
    public const string Argument = "--runtime-config";

    private static readonly Regex SecretTopLevelName = new("key|password|secret|token",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SecretFlattenedKey = new("(^|__)[^_]*(key|password|secret|token)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SecretExemption = new("MaxSidePx",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The file named by <c>--runtime-config &lt;file&gt;</c> or <c>--runtime-config=&lt;file&gt;</c>; null when absent.</summary>
    public static string? FindPath(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i] ?? "";
            string? value = null;
            bool matched = false;

            if (string.Equals(arg, Argument, StringComparison.OrdinalIgnoreCase))
            {
                matched = true;
                value = i + 1 < args.Count ? args[i + 1] : null;
            }
            else if (arg.StartsWith(Argument + "=", StringComparison.OrdinalIgnoreCase))
            {
                matched = true;
                value = arg[(Argument.Length + 1)..];
            }

            if (!matched)
                continue;
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"{Argument} needs a file path.");
            return value.Trim().Trim('"');
        }

        return null;
    }

    /// <summary>
    /// Reads and flattens the file ("Section:Key", arrays indexed). Throws
    /// <see cref="InvalidDataException"/> for a refused key or a malformed file and
    /// <see cref="FileNotFoundException"/> when the file does not exist.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Runtime config file not found: {fullPath}", fullPath);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(fullPath));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"Runtime config {fullPath} is not valid JSON (line {ex.LineNumber + 1}).", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"Runtime config {fullPath} must be a JSON object.");

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (SecretTopLevelName.IsMatch(property.Name))
                    throw new InvalidDataException(
                        $"Runtime config {fullPath} contains '{property.Name}'. Secrets never go in config files.");
            }

            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            Flatten(document.RootElement, prefix: "", values, fullPath);

            foreach (string key in values.Keys)
            {
                string environmentForm = key.Replace(":", "__", StringComparison.Ordinal);
                if (SecretFlattenedKey.IsMatch(environmentForm) && !SecretExemption.IsMatch(environmentForm))
                    throw new InvalidDataException(
                        $"Runtime config {fullPath} sets '{key}'. Secrets never go in config files.");
            }

            return values;
        }
    }

    /// <summary>
    /// Adds the file named in <paramref name="args"/>, if any, as the last configuration
    /// source. Returns false with a message (no values) when the file is missing or refused;
    /// the caller must then stop with a non-zero exit code.
    /// </summary>
    public static bool TryAdd(
        IConfigurationBuilder configuration,
        IReadOnlyList<string> args,
        out string? path,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        path = null;
        error = null;
        try
        {
            path = FindPath(args);
            if (path is null)
                return true;

            path = Path.GetFullPath(path);
            configuration.AddInMemoryCollection(Load(path));
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            error = $"Refusing to start: {ex.Message}";
            return false;
        }
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string?> values, string file)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.Name.StartsWith('_'))
                        continue;
                    if (property.Name.Contains(':', StringComparison.Ordinal))
                        throw new InvalidDataException(
                            $"Runtime config {file}: key '{property.Name}' contains ':', which .NET configuration treats as a section separator.");
                    string key = prefix.Length == 0 ? property.Name : prefix + ":" + property.Name;
                    Flatten(property.Value, key, values, file);
                }
                break;

            case JsonValueKind.Array:
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                    Flatten(item, prefix + ":" + index++, values, file);
                break;

            case JsonValueKind.String:
                values[prefix] = element.GetString();
                break;

            case JsonValueKind.True:
                values[prefix] = "true";
                break;

            case JsonValueKind.False:
                values[prefix] = "false";
                break;

            case JsonValueKind.Number:
                values[prefix] = element.GetRawText();
                break;

            // JsonValueKind.Null: no value, like Read-CgConfig.
        }
    }
}
