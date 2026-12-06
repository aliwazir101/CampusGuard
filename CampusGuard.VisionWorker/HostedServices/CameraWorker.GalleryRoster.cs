using CampusGuard.Core.Application.Persons;
using Microsoft.Extensions.Logging;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// REC-1 R1b: the gallery keeps each person's name and templates in memory, and
/// the Enroll folder watcher only sees file changes. A person deleted or renamed
/// directly in the database therefore stayed in the loaded gallery until the
/// next folder change or restart. The reload coordinator now asks
/// <see cref="PersonRosterChanged"/> about once a minute; the answer is one
/// cheap read (IFaceDatabase.GetPersonRosterStamp) compared with the stamp
/// taken at the last load, and only a difference reloads the gallery.
///
/// Access decisions never depended on this: RecordAccessEvent re-reads the
/// person for every event and rejects a missing or inactive one.
/// </summary>
public partial class CameraWorker
{
    private readonly object _rosterSync = new();
    private string _rosterStampAtLoad = string.Empty;
    private bool _rosterStampTaken;

    /// <summary>Empty = the database could not be read (cannot tell).</summary>
    private string ReadPersonRosterStamp()
    {
        try { return _database.GetPersonRosterStamp() ?? string.Empty; }
        catch { return string.Empty; }
    }

    /// <summary>Called when a load finishes, with the stamp read before it started.</summary>
    private void RememberPersonRoster(string stampBeforeLoad)
    {
        string stamp = PersonRosterStamp.AfterLoad(stampBeforeLoad, ReadPersonRosterStamp());
        lock (_rosterSync)
        {
            _rosterStampAtLoad = stamp;
            _rosterStampTaken = true;
        }
    }

    private bool PersonRosterChanged()
    {
        string baseline;
        lock (_rosterSync)
        {
            if (!_rosterStampTaken) return false; // nothing loaded yet
            baseline = _rosterStampAtLoad;
        }

        string current = ReadPersonRosterStamp();
        if (current.Length == 0 || string.Equals(current, baseline, StringComparison.Ordinal))
            return false;

        // No names and no stamp in the log: the stamp is a hash, the reason is enough.
        _logger.LogInformation("Person records changed in the database; reloading the face gallery.");
        return true;
    }
}
