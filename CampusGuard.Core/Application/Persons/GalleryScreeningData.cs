using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons;

/// <summary>
/// REC-1 R2a.1: one fingerprint for "the Enroll folder and the cached
/// templates", computed the same way by the Worker (at the end of a completed
/// gallery load, from what it scanned and kept) and by the dashboard (from the
/// folder and the database as they are now).
///
/// Files: every image the gallery load enumerates in a canonical PersonId
/// folder of an existing person, with the SHA-256 of its bytes. A photo the
/// load rejected has no cached template but is still listed, so a bad photo
/// never blocks anything; a file the load could not read is listed as
/// <see cref="UnreadableFile"/> and can never match.
/// Cached templates: every FaceEmbeddings row (profile, source key, SHA-256).
/// </summary>
public static class GalleryScanFingerprint
{
    /// <summary>The patterns and order of the gallery load (OpenCvFaceGallery).</summary>
    public static readonly string[] ImagePatterns = { "*.jpg", "*.jpeg", "*.png", "*.bmp" };

    /// <summary>Recorded by the Worker for a file it could not read.</summary>
    public const string UnreadableFile = "UNREADABLE";

    public static string Compute(
        IEnumerable<(int PersonId, string FileName, string FileSha256)> files,
        IEnumerable<(int ProfileId, string SourceKey, string FileSha256)> cachedTemplates)
    {
        var lines = new List<string>();

        foreach (var file in files)
            lines.Add("F|" + Number(file.PersonId) + "|" + (file.FileName ?? "") + "|" + Upper(file.FileSha256));

        foreach (var row in cachedTemplates)
            lines.Add("C|" + Number(row.ProfileId) + "|" + (row.SourceKey ?? "") + "|" + Upper(row.FileSha256));

        lines.Sort(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines))));
    }

    public static string Compute(
        IEnumerable<(int PersonId, string FileName, string FileSha256)> files,
        IEnumerable<FaceEmbedding> cachedTemplates) =>
        Compute(files, cachedTemplates.Select(row => (row.ProfileId, row.SourceFile ?? "", row.FileSha256 ?? "")));

    /// <summary>
    /// The Enroll files exactly as a gallery load would see them, or null when
    /// that cannot be told: the root is missing, a file cannot be read, a
    /// folder is not in the PersonId format yet (the Worker migrates it on its
    /// next load), or two folders claim the same person (the load refuses).
    /// </summary>
    public static List<(int PersonId, string FileName, string FileSha256)>? ReadEnrollFiles(
        string? enrollRoot, ISet<int> existingPersonIds)
    {
        if (string.IsNullOrWhiteSpace(enrollRoot) || !Directory.Exists(enrollRoot))
            return null;

        var files = new List<(int, string, string)>();
        var claimed = new HashSet<int>();

        try
        {
            foreach (string folder in Directory.GetDirectories(enrollRoot)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var info = EnrollmentFolderIdentity.Parse(Path.GetFileName(folder));
                if (!info.IsCanonical)
                    return null;

                int personId = info.PersonId!.Value;
                if (!existingPersonIds.Contains(personId))
                    continue;                                  // the load ignores an orphan folder
                if (!claimed.Add(personId))
                    return null;

                foreach (string pattern in ImagePatterns)
                {
                    foreach (string file in Directory.GetFiles(folder, pattern)
                                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    {
                        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
                        files.Add((personId, Path.GetFileName(file), sha));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return files;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Upper(string? value) => (value ?? "").Trim().ToUpperInvariant();
}

/// <summary>
/// REC-1 R2a.1: the cached templates a camera-template screening may use, and
/// whether they are current. Fail closed: anything that cannot be confirmed
/// (no completed gallery load recorded, a changed folder, a changed cache, an
/// unreadable file, a database error) is "not current", and the caller must
/// refuse the add.
/// </summary>
public sealed record GalleryScreeningData(
    bool IsCurrent,
    string Reason,
    IReadOnlyList<FaceEmbedding> Templates,
    string? CurrentFingerprint,
    GalleryScanState? LastScan)
{
    public const string Current = "Current";
    public const string NoCompletedLoad = "NoCompletedLoad";
    public const string Changed = "ChangedSinceLastLoad";
    public const string EnrollNotSettled = "EnrollFolderNotSettled";
    public const string DatabaseUnavailable = "DatabaseUnavailable";

    public static GalleryScreeningData Read(IFaceDatabase database, string? enrollRoot)
    {
        GalleryScanState? scan;
        List<FaceEmbedding> templates;
        HashSet<int> personIds;

        try
        {
            scan = database.GetGalleryScanState();
            templates = database.LoadActiveEmbeddings().ToList();
            personIds = database.GetPersons().Select(person => person.Id).ToHashSet();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return NotCurrent(DatabaseUnavailable, null, null);
        }

        var files = GalleryScanFingerprint.ReadEnrollFiles(enrollRoot, personIds);
        if (files == null)
            return NotCurrent(EnrollNotSettled, null, scan);

        string fingerprint = GalleryScanFingerprint.Compute(files, templates);

        if (scan == null || string.IsNullOrEmpty(scan.Fingerprint))
            return NotCurrent(NoCompletedLoad, fingerprint, scan);

        if (!string.Equals(scan.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
            return NotCurrent(Changed, fingerprint, scan);

        return new GalleryScreeningData(true, Current, templates, fingerprint, scan);
    }

    private static GalleryScreeningData NotCurrent(string reason, string? fingerprint, GalleryScanState? scan) =>
        new(false, reason, Array.Empty<FaceEmbedding>(), fingerprint, scan);
}
