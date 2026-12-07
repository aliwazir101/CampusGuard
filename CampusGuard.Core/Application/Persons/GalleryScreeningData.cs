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
    /// The Enroll files exactly as a gallery load would see them. When that
    /// cannot be told, Files is null and Problem names the cause, with the
    /// folder or file in Subject (for the administrator; never logged):
    /// the root is missing, a folder is not in the PersonId format (the Worker
    /// converts such a folder on its next load, unless it cannot), two folders
    /// claim the same person (the load refuses), or a file cannot be read.
    /// </summary>
    public static EnrollFolderScan ReadEnrollFiles(string? enrollRoot, ISet<int> existingPersonIds)
    {
        if (string.IsNullOrWhiteSpace(enrollRoot) || !Directory.Exists(enrollRoot))
            return EnrollFolderScan.Failed(GalleryScreeningData.EnrollRootUnavailable, "");

        var files = new List<(int, string, string)>();
        var claimed = new Dictionary<int, string>();
        string current = "";

        try
        {
            foreach (string folder in Directory.GetDirectories(enrollRoot)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                string folderName = Path.GetFileName(folder);
                var info = EnrollmentFolderIdentity.Parse(folderName);
                if (!info.IsCanonical)
                    return EnrollFolderScan.Failed(GalleryScreeningData.FolderNotConverted, folderName);

                int personId = info.PersonId!.Value;
                if (!existingPersonIds.Contains(personId))
                    continue;                                  // the load ignores an orphan folder
                if (claimed.TryGetValue(personId, out string? first))
                    return EnrollFolderScan.Failed(GalleryScreeningData.DuplicateFolders,
                        "\"" + first + "\" and \"" + folderName + "\"");
                claimed[personId] = folderName;

                foreach (string pattern in ImagePatterns)
                {
                    foreach (string file in Directory.GetFiles(folder, pattern)
                                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    {
                        current = folderName + "/" + Path.GetFileName(file);
                        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
                        files.Add((personId, Path.GetFileName(file), sha));
                    }
                }
                current = "";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return current.Length > 0
                ? EnrollFolderScan.Failed(GalleryScreeningData.FileUnreadable, current)
                : EnrollFolderScan.Failed(GalleryScreeningData.EnrollRootUnavailable, "");
        }

        return new EnrollFolderScan(files, "", "");
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Upper(string? value) => (value ?? "").Trim().ToUpperInvariant();
}

/// <summary>The Enroll files, or why they cannot be listed (see ReadEnrollFiles).</summary>
public sealed record EnrollFolderScan(
    List<(int PersonId, string FileName, string FileSha256)>? Files,
    string Problem,
    string Subject)
{
    internal static EnrollFolderScan Failed(string problem, string subject) => new(null, problem, subject);
}

/// <summary>
/// REC-1 R2a.1: the cached templates a camera-template screening may use, and
/// whether they are current. Fail closed: anything that cannot be confirmed
/// (no completed gallery load recorded, a changed folder, a changed cache, an
/// unreadable file, a database error) is "not current", and the caller must
/// refuse the add. R2b: Reason and Subject tell the administrator the real
/// cause (Subject = the folder or file concerned; shown, never logged).
/// </summary>
public sealed record GalleryScreeningData(
    bool IsCurrent,
    string Reason,
    IReadOnlyList<FaceEmbedding> Templates,
    string? CurrentFingerprint,
    GalleryScanState? LastScan,
    string Subject = "")
{
    public const string Current = "Current";

    // The Worker has not caught up yet: it will by itself.
    public const string NoCompletedLoad = "NoCompletedLoad";
    public const string Changed = "ChangedSinceLastLoad";

    // Something in the Enroll folder needs a person to look at it.
    public const string FolderNotConverted = "EnrollFolderNotConverted";
    public const string DuplicateFolders = "EnrollFolderDuplicate";
    public const string FileUnreadable = "EnrollFileUnreadable";
    public const string EnrollRootUnavailable = "EnrollFolderUnavailable";

    public const string DatabaseUnavailable = "DatabaseUnavailable";

    /// <summary>True when the Worker will catch up by itself; false when someone must act.</summary>
    public bool IsWaitingForWorker => Reason is NoCompletedLoad or Changed;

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

        var enroll = GalleryScanFingerprint.ReadEnrollFiles(enrollRoot, personIds);
        if (enroll.Files == null)
            return NotCurrent(enroll.Problem, null, scan) with { Subject = enroll.Subject };

        string fingerprint = GalleryScanFingerprint.Compute(enroll.Files, templates);

        if (scan == null || string.IsNullOrEmpty(scan.Fingerprint))
            return NotCurrent(NoCompletedLoad, fingerprint, scan);

        if (!string.Equals(scan.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
            return NotCurrent(Changed, fingerprint, scan);

        return new GalleryScreeningData(true, Current, templates, fingerprint, scan);
    }

    private static GalleryScreeningData NotCurrent(string reason, string? fingerprint, GalleryScanState? scan) =>
        new(false, reason, Array.Empty<FaceEmbedding>(), fingerprint, scan);
}
