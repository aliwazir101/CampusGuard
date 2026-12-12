namespace CampusGuard.Core.Application.Alerts;

/// <summary>
/// UI-3: "What to do now" for each kind of alert: two to four short steps for
/// a gate operator, in plain English. One static list, so the words are the
/// same on every screen; an unknown kind gets the safe default.
/// </summary>
public static class AlertGuidance
{
    /// <summary>
    /// UI-PLAN P4b (owner's rehearsal note): the steps of one stored alert. An enrolment
    /// check follows the reason in its stored message: a photo refused for the picture
    /// itself (no face, no clear face, another photo problem) gets the photo steps, a face
    /// check that could not run says so, and a possible duplicate keeps the steps it had.
    /// Wording only: when and whether an alert is raised does not change.
    /// </summary>
    public static IReadOnlyList<string> Steps(AlertKind kind, string? storedMessage) =>
        kind == AlertKind.EnrolmentScreening ? Steps(EnrolmentReasonOf(storedMessage)) : Steps(kind);

    /// <summary>Why an enrolment check alert was raised, read from its stored message. Anything else counts as a possible duplicate.</summary>
    public static EnrolmentCheckReason EnrolmentReasonOf(string? storedMessage)
    {
        string text = storedMessage ?? "";
        if (text.Contains("failed enrollment validation", StringComparison.OrdinalIgnoreCase))
            return EnrolmentCheckReason.PhotoRefused;
        if (text.Contains("screening could not run", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("was NOT face-screened", StringComparison.OrdinalIgnoreCase))
            return EnrolmentCheckReason.CheckDidNotRun;
        return EnrolmentCheckReason.PossibleDuplicate;
    }

    public static IReadOnlyList<string> Steps(EnrolmentCheckReason reason) => reason switch
    {
        EnrolmentCheckReason.PhotoRefused =>
        [
            "The photo was not saved. Take a new photo from 1 to 1.5 m, head and shoulders.",
            "Acknowledge when it is settled."
        ],
        EnrolmentCheckReason.CheckDidNotRun =>
        [
            "The face check could not run, so the photo was not compared with the people on record.",
            "Tell an administrator.",
            "Acknowledge when the administrator knows."
        ],
        _ => Steps(AlertKind.EnrolmentScreening)
    };

    public static IReadOnlyList<string> Steps(AlertKind kind) => kind switch
    {
        AlertKind.WatchlistFace =>
        [
            "Compare the snapshot with the photo on record. Is it the same person?",
            "If yes, call the gate guard and the security supervisor now.",
            "Press Acknowledge so other operators know you are handling it.",
            "Create an incident if the person must be followed up."
        ],
        AlertKind.VipFace =>
        [
            "Tell the duty supervisor that this person has arrived.",
            "Press Acknowledge when the supervisor knows."
        ],
        AlertKind.RestrictedAreaPerson =>
        [
            "Check who it is and whether they should be in this area.",
            "Ask the nearest guard to go to the area.",
            "If the person should be allowed, ask an administrator to add them to the area's list.",
            "Acknowledge, and create an incident if the entry was not allowed."
        ],
        AlertKind.RestrictedAreaUnknown =>
        [
            "Look at the snapshots. Do you know this person?",
            "Ask the nearest guard to check the area.",
            "A new staff member: enrol them from Unknown faces.",
            "Otherwise acknowledge and create an incident."
        ],
        AlertKind.RestrictedAreaReview =>
        [
            "Look at the snapshots: the system could not be sure who this is.",
            "Ask the nearest guard to check the area.",
            "Acknowledge when the person has been identified."
        ],
        AlertKind.RestrictedAreaDegraded or AlertKind.AccessConfigurationDegraded =>
        [
            "The door stayed closed. Ask the guard to let allowed people in by hand.",
            "Tell an administrator: the access rules could not be read.",
            "Acknowledge when the administrator knows."
        ],
        AlertKind.CardFaceMismatch =>
        [
            "Entry was refused. Ask the guard at the door to check who the person is.",
            "If the card was borrowed or stolen, keep the card and create an incident.",
            "Acknowledge when it is settled."
        ],
        AlertKind.InvalidCredential =>
        [
            "Entry was refused. Ask the guard why the card is not valid: expired, blocked or lost.",
            "If the card was reported lost or stolen, create an incident.",
            "Acknowledge when it is settled."
        ],
        AlertKind.WatchlistPlate =>
        [
            "Look at the plate picture. Was the plate read correctly?",
            "If yes, tell the gate guard and the security supervisor now.",
            "Press Acknowledge so other operators know you are handling it.",
            "Create an incident if the vehicle must be followed up."
        ],
        AlertKind.EnrolmentScreening =>
        [
            "Open both people in People and compare their photos.",
            "The same person: add the photo to the record that already exists.",
            "Two different people: ask an administrator to enrol the photo.",
            "Acknowledge when it is settled."
        ],
        AlertKind.GalleryConflict =>
        [
            "Open both people in People and compare their photos.",
            "If they are one person, ask an administrator to remove the duplicate.",
            "Acknowledge when it is settled."
        ],
        AlertKind.CameraOffline =>
        [
            "Ask the nearest guard to check the power light on the camera.",
            "Check the network cable and the switch port.",
            "Still offline after 15 minutes? Call IT support.",
            "Acknowledge so other operators know it is being handled."
        ],
        AlertKind.WorkerStopped =>
        [
            "Faces and plates are not being read. Tell an administrator now.",
            "The administrator restarts the Vision Worker on the server.",
            "Until it is back, ask the guards to check people and vehicles by hand."
        ],
        AlertKind.DashboardUnreachable =>
        [
            "Reload this page. If it loads, the dashboard is back.",
            "If pages stay slow or old, tell an administrator.",
            "Acknowledge when it works again."
        ],
        AlertKind.RecognitionDegraded =>
        [
            "Faces are not being recognised. Tell an administrator now.",
            "Until it is fixed, ask the guards to check people by hand.",
            "Acknowledge when the administrator knows."
        ],
        AlertKind.CameraRestored or AlertKind.WorkerRestored or AlertKind.DashboardRestored
            or AlertKind.RecognitionRecovered =>
        [
            "Nothing to fix: the problem has ended.",
            "Press Acknowledge to take it off the open list."
        ],
        _ => Default
    };

    /// <summary>For a kind nobody wrote steps for.</summary>
    public static IReadOnlyList<string> Default { get; } =
    [
        "Read the alert and check the camera or device it names.",
        "If you are not sure what it means, tell your supervisor.",
        "Press Acknowledge when someone is handling it."
    ];
}

/// <summary>UI-PLAN P4b: why an enrolment check alert was raised (from its stored message).</summary>
public enum EnrolmentCheckReason
{
    /// <summary>The photo looks like someone on record (the steps it always had).</summary>
    PossibleDuplicate,

    /// <summary>The photo was refused for the picture itself: no face, no clear face, or another photo problem.</summary>
    PhotoRefused,

    /// <summary>The face check could not run, so the photo was not compared.</summary>
    CheckDidNotRun
}
