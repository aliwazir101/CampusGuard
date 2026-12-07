using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CampusGuard.VisionWorker.Evaluation;

public sealed record EvalSubject(string Code, bool Enrolled, string ConsentFormNo, bool Withdrawn, string Attributes);

public sealed record EvalCamera(string Code, string Model, string Resolution, string Fps, string Notes);

public sealed record EvalEnrollPhoto(string File, string SubjectCode, string EnrollSet, string CameraCode, string CapturedOn);

public sealed record EvalClip(
    string ClipId, string File, string CameraCode, IReadOnlyList<string> Subjects, string Protocol,
    string DistanceM, string AngleDeg, string Lighting, string Accessories, string Motion,
    int GroupSize, bool Bystanders, string RecordedOn, string Notes)
{
    public bool IsSingleSubject => Subjects.Count == 1;
}

public sealed record EvalSegment(string ClipId, double StartS, double EndS, string DistanceM, string AngleDeg);

/// <summary>
/// REC-1 R3: the dataset manifests (Annex B section 2), read and checked row by
/// row. CSV on purpose: the team fills them in Excel. Subjects are codes only
/// (S.. enrolled, U.. never enrolled); a withdrawn subject is skipped by every
/// run and listed with the files to delete.
/// </summary>
public sealed class EvalDataset
{
    public static readonly string[] SubjectColumns = { "subject_code", "enrolled", "consent_form_no", "withdrawn", "attributes" };
    public static readonly string[] CameraColumns = { "camera_code", "model", "resolution", "fps", "codec", "bitrate_kbps", "lens_mm", "mount_height_m", "notes" };
    public static readonly string[] EnrollColumns = { "file", "subject_code", "enroll_set", "camera_code", "captured_on" };
    public static readonly string[] ClipColumns =
    {
        "clip_id", "file", "camera_code", "subjects", "protocol", "distance_m", "angle_deg", "lighting", "accessories",
        "motion", "group_size", "bystanders", "recorded_on", "notes"
    };
    public static readonly string[] SegmentColumns = { "clip_id", "start_s", "end_s", "distance_m", "angle_deg" };

    public static readonly string[] Protocols = { "ladder8", "angles8@2m", "angles8@4m", "walk", "stand", "group" };
    public static readonly string[] Lightings = { "day", "evening", "ir", "backlit" };
    public static readonly string[] AccessoryValues = { "none", "cap", "glasses", "sunglasses", "mask", "hijab" };
    public static readonly string[] Motions = { "stand", "walk" };
    public static readonly string[] EnrollSets = { "webcam", "phone", "ipcam" };
    public static readonly string[] Angles = { "", "0", "30", "60" };

    private static readonly Regex SubjectCode = new(@"^[SU][0-9]{2,4}$", RegexOptions.CultureInvariant);
    private static readonly Regex CameraCode = new(@"^[A-Z][A-Z0-9_]{0,23}$", RegexOptions.CultureInvariant);
    private static readonly Regex ClipIdPattern = new(@"^[A-Za-z0-9_\-]{1,80}$", RegexOptions.CultureInvariant);

    public string Root { get; private init; } = "";
    public List<EvalSubject> Subjects { get; } = new();
    public List<EvalCamera> Cameras { get; } = new();
    public List<EvalEnrollPhoto> Enroll { get; } = new();
    public List<EvalClip> Clips { get; } = new();
    public List<EvalSegment> Segments { get; } = new();

    /// <summary>Problems that stop a run (bad rows, missing files, unknown codes).</summary>
    public List<string> Errors { get; } = new();

    /// <summary>Things to know that do not stop a run (unlisted files, withdrawn subjects).</summary>
    public List<string> Warnings { get; } = new();

    /// <summary>Files that belong to withdrawn subjects: the owner deletes them.</summary>
    public List<string> FilesToDelete { get; } = new();

    public bool IsValid => Errors.Count == 0;

    public IReadOnlySet<string> WithdrawnCodes =>
        Subjects.Where(s => s.Withdrawn).Select(s => s.Code).ToHashSet(StringComparer.Ordinal);

    public string FullPath(string relative) => Path.GetFullPath(Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar)));

    public static EvalDataset Load(string root)
    {
        var dataset = new EvalDataset { Root = Path.GetFullPath(root) };
        if (!Directory.Exists(dataset.Root))
        {
            dataset.Errors.Add("The dataset folder does not exist.");
            return dataset;
        }

        var subjects = dataset.ReadTable("subjects.csv", SubjectColumns, required: true);
        var cameras = dataset.ReadTable("cameras.csv", CameraColumns, required: true);
        var enroll = dataset.ReadTable("enroll.csv", EnrollColumns, required: true);
        var clips = dataset.ReadTable("clips.csv", ClipColumns, required: true);
        var segments = dataset.ReadTable("segments.csv", SegmentColumns, required: false);

        dataset.ParseSubjects(subjects);
        dataset.ParseCameras(cameras);
        dataset.ParseEnroll(enroll);
        dataset.ParseClips(clips);
        dataset.ParseSegments(segments);
        dataset.CheckUnlistedFiles();
        return dataset;
    }

    private List<(int Line, Dictionary<string, string> Row)> ReadTable(string name, string[] columns, bool required)
    {
        var rows = new List<(int, Dictionary<string, string>)>();
        string path = Path.Combine(Root, name);
        if (!File.Exists(path))
        {
            if (required) Errors.Add($"{name}: file missing.");
            return rows;
        }

        List<List<string>> records;
        try
        {
            records = EvalCsv.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            Errors.Add($"{name}: cannot be read ({ex.GetType().Name}).");
            return rows;
        }

        if (records.Count == 0)
        {
            Errors.Add($"{name}: no header row.");
            return rows;
        }

        var header = records[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        foreach (string column in columns)
            if (!header.Contains(column))
                Errors.Add($"{name}: column '{column}' missing.");
        if (columns.Any(c => !header.Contains(c)))
            return rows;

        for (int i = 1; i < records.Count; i++)
        {
            var record = records[i];
            if (record.All(string.IsNullOrWhiteSpace))
                continue;
            var row = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int c = 0; c < header.Count; c++)
                row[header[c]] = c < record.Count ? record[c].Trim() : "";
            rows.Add((i + 1, row));
        }

        return rows;
    }

    private void ParseSubjects(List<(int Line, Dictionary<string, string> Row)> rows)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (line, row) in rows)
        {
            string code = row["subject_code"];
            string where = $"subjects.csv line {line}";
            if (!SubjectCode.IsMatch(code)) { Errors.Add($"{where}: subject_code '{code}' is not S.. or U.. with digits."); continue; }
            if (!seen.Add(code)) { Errors.Add($"{where}: subject_code {code} appears twice."); continue; }
            if (!TryYesNo(row["enrolled"], out bool enrolled)) Errors.Add($"{where}: enrolled must be yes or no.");
            if (!TryYesNo(row["withdrawn"], out bool withdrawn)) Errors.Add($"{where}: withdrawn must be yes or no.");
            if (enrolled != code.StartsWith('S')) Errors.Add($"{where}: S codes are enrolled (yes), U codes are not (no).");
            if (!withdrawn && row["consent_form_no"].Length == 0) Errors.Add($"{where}: consent_form_no is empty.");
            Subjects.Add(new EvalSubject(code, enrolled, row["consent_form_no"], withdrawn, row["attributes"]));
            if (withdrawn) Warnings.Add($"{code} is withdrawn: skipped by every run.");
        }

        if (Subjects.Count == 0 && rows.Count == 0 && Errors.Count == 0)
            Errors.Add("subjects.csv: no subject rows.");
    }

    private void ParseCameras(List<(int Line, Dictionary<string, string> Row)> rows)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (line, row) in rows)
        {
            string code = row["camera_code"];
            if (!CameraCode.IsMatch(code)) { Errors.Add($"cameras.csv line {line}: camera_code '{code}' must be capitals and digits."); continue; }
            if (!seen.Add(code)) { Errors.Add($"cameras.csv line {line}: camera_code {code} appears twice."); continue; }
            Cameras.Add(new EvalCamera(code, row["model"], row["resolution"], row["fps"], row["notes"]));
        }
    }

    private void ParseEnroll(List<(int Line, Dictionary<string, string> Row)> rows)
    {
        var subjects = Subjects.ToDictionary(s => s.Code, StringComparer.Ordinal);
        var cameras = Cameras.Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (line, row) in rows)
        {
            string where = $"enroll.csv line {line}";
            string file = row["file"].Replace('\\', '/');
            string code = row["subject_code"];
            string set = row["enroll_set"];
            string camera = row["camera_code"];

            if (!subjects.TryGetValue(code, out var subject)) { Errors.Add($"{where}: subject_code {code} is not in subjects.csv."); continue; }
            if (!subject.Enrolled) { Errors.Add($"{where}: {code} is not enrolled, so it has no enrollment photos."); continue; }
            if (!IsSafeRelative(file, "enroll/")) { Errors.Add($"{where}: file must be a relative path under enroll/."); continue; }
            if (!file.StartsWith($"enroll/{code}/", StringComparison.OrdinalIgnoreCase)) Errors.Add($"{where}: file must be under enroll/{code}/.");
            if (!EnrollSets.Contains(set)) Errors.Add($"{where}: enroll_set must be one of {string.Join(", ", EnrollSets)}.");
            if (set == "ipcam" && !cameras.Contains(camera)) Errors.Add($"{where}: an ipcam photo needs a camera_code from cameras.csv.");
            if (camera.Length > 0 && !cameras.Contains(camera)) Errors.Add($"{where}: camera_code {camera} is not in cameras.csv.");
            if (!files.Add(file)) Errors.Add($"{where}: file listed twice.");
            if (subject.Withdrawn) { FilesToDelete.Add(file); continue; }
            if (!File.Exists(FullPath(file))) { Errors.Add($"{where}: file not found."); continue; }
            Enroll.Add(new EvalEnrollPhoto(file, code, set, camera, row["captured_on"]));
        }
    }

    private void ParseClips(List<(int Line, Dictionary<string, string> Row)> rows)
    {
        var subjects = Subjects.ToDictionary(s => s.Code, StringComparer.Ordinal);
        var cameras = Cameras.Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (line, row) in rows)
        {
            string where = $"clips.csv line {line}";
            string id = row["clip_id"];
            string file = row["file"].Replace('\\', '/');
            string camera = row["camera_code"];
            var codes = row["subjects"].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            int before = Errors.Count;

            if (!ClipIdPattern.IsMatch(id)) Errors.Add($"{where}: clip_id '{id}' must be letters, digits, '_' or '-'.");
            else if (!ids.Add(id)) Errors.Add($"{where}: clip_id {id} appears twice.");
            if (!cameras.Contains(camera)) Errors.Add($"{where}: camera_code {camera} is not in cameras.csv.");
            if (!IsSafeRelative(file, "clips/")) Errors.Add($"{where}: file must be a relative path under clips/.");
            if (codes.Length == 0) Errors.Add($"{where}: subjects is empty.");
            foreach (string code in codes)
                if (!subjects.ContainsKey(code)) Errors.Add($"{where}: subject {code} is not in subjects.csv.");
            if (codes.Distinct(StringComparer.Ordinal).Count() != codes.Length) Errors.Add($"{where}: a subject is listed twice.");

            string protocol = row["protocol"];
            if (!Protocols.Contains(protocol)) Errors.Add($"{where}: protocol must be one of {string.Join(", ", Protocols)}.");
            string distance = row["distance_m"];
            if (protocol == "ladder8" && distance.Length > 0) Errors.Add($"{where}: distance_m stays empty for a ladder clip.");
            if (distance.Length > 0 && !IsDistance(distance)) Errors.Add($"{where}: distance_m must be a number or a range like 8-1.");
            string angle = row["angle_deg"];
            if (!Angles.Contains(angle)) Errors.Add($"{where}: angle_deg must be 0, 30, 60 or empty.");
            if (protocol.StartsWith("angles8", StringComparison.Ordinal) && angle.Length > 0) Errors.Add($"{where}: angle_deg stays empty for an angles clip.");
            if (!Lightings.Contains(row["lighting"])) Errors.Add($"{where}: lighting must be one of {string.Join(", ", Lightings)}.");
            string accessories = row["accessories"];
            var accessoryTokens = accessories.Split('+', StringSplitOptions.TrimEntries);
            if (accessories.Length == 0 || accessoryTokens.Any(t => !AccessoryValues.Contains(t)) ||
                (accessoryTokens.Length > 1 && accessoryTokens.Contains("none")))
                Errors.Add($"{where}: accessories must be none or values from {string.Join(", ", AccessoryValues.Skip(1))} joined with +.");
            if (!Motions.Contains(row["motion"])) Errors.Add($"{where}: motion must be stand or walk.");
            if (!int.TryParse(row["group_size"], NumberStyles.None, CultureInfo.InvariantCulture, out int groupSize) || groupSize < 1)
                Errors.Add($"{where}: group_size must be a whole number of at least 1.");
            else if (groupSize != codes.Length)
                Errors.Add($"{where}: group_size {groupSize} does not match the {codes.Length} listed subject(s).");
            if (codes.Length > 1 && protocol != "group") Errors.Add($"{where}: several subjects need protocol group.");
            if (!TryYesNo(row["bystanders"], out bool bystanders)) Errors.Add($"{where}: bystanders must be yes or no.");

            if (codes.Any(c => subjects.TryGetValue(c, out var s) && s.Withdrawn))
            {
                FilesToDelete.Add(file);
                continue;
            }

            if (Errors.Count > before) continue;
            if (!File.Exists(FullPath(file))) { Errors.Add($"{where}: file not found."); continue; }

            Clips.Add(new EvalClip(id, file, camera, codes, protocol, distance, angle, row["lighting"], accessories,
                row["motion"], groupSize, bystanders, row["recorded_on"], row["notes"]));
        }
    }

    private void ParseSegments(List<(int Line, Dictionary<string, string> Row)> rows)
    {
        var clips = Clips.Select(c => c.ClipId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (line, row) in rows)
        {
            string where = $"segments.csv line {line}";
            if (!clips.Contains(row["clip_id"])) { Warnings.Add($"{where}: clip {row["clip_id"]} is not a usable clip; row ignored."); continue; }
            if (!double.TryParse(row["start_s"], NumberStyles.Float, CultureInfo.InvariantCulture, out double start) ||
                !double.TryParse(row["end_s"], NumberStyles.Float, CultureInfo.InvariantCulture, out double end) ||
                start < 0 || end <= start)
            {
                Errors.Add($"{where}: start_s and end_s must be seconds with end after start.");
                continue;
            }
            if (row["distance_m"].Length > 0 && !IsDistance(row["distance_m"])) Errors.Add($"{where}: distance_m must be a number.");
            if (!Angles.Contains(row["angle_deg"])) Errors.Add($"{where}: angle_deg must be 0, 30, 60 or empty.");
            Segments.Add(new EvalSegment(row["clip_id"], start, end, row["distance_m"], row["angle_deg"]));
        }
    }

    private void CheckUnlistedFiles()
    {
        var listed = Enroll.Select(e => e.File).Concat(Clips.Select(c => c.File)).Concat(FilesToDelete)
            .Select(f => FullPath(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in new[] { "enroll", "clips" })
        {
            string full = Path.Combine(Root, folder);
            if (!Directory.Exists(full)) continue;
            int unlisted = Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Count(f => !listed.Contains(Path.GetFullPath(f)));
            if (unlisted > 0)
                Warnings.Add($"{unlisted} file(s) under {folder}\\ have no manifest row and are not used.");
        }
    }

    private static bool TryYesNo(string value, out bool result)
    {
        result = string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);
        return result || string.Equals(value, "no", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDistance(string value)
    {
        var parts = value.Split('-');
        return parts.Length is 1 or 2 && parts.All(p =>
            double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0 && d < 100);
    }

    private static bool IsSafeRelative(string file, string prefix) =>
        file.Length > prefix.Length &&
        file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        !Path.IsPathRooted(file) &&
        !file.Split('/').Any(part => part is "" or "." or "..") &&
        file.IndexOf(':') < 0;
}

/// <summary>A small RFC 4180 reader (quotes, doubled quotes, CRLF or LF, an optional BOM).</summary>
public static class EvalCsv
{
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        int i = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;

        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
                continue;
            }

            switch (c)
            {
                case '"' when field.Length == 0: quoted = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n': row.Add(field.ToString()); field.Clear(); rows.Add(row); row = new List<string>(); break;
                default: field.Append(c); break;
            }
        }

        if (quoted)
            throw new FormatException("Unterminated quoted field.");
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    public static string Escape(string value) =>
        value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
