using CampusGuard.Core.Application.Cameras;
using CampusGuard.Core.Domain.Hardware;

namespace CampusGuard.Web.Components.Pages;

/// <summary>What the brand search found: the family whose address opened (null when none did) and the last test's result.</summary>
public sealed record BrandProbeOutcome(CameraAddressFamily? Found, RtspValidationResult Last, bool Stopped);

/// <summary>
/// UI-PLAN P4b (owner's rehearsal note): with "Not sure" the form tries the Dahua
/// address, then the Hikvision one, through the existing stream test with the typed
/// account, and stops at the first that opens. It also stops when the camera refuses
/// the account: the same wrong password on a second address only counts as another
/// bad try, and Dahua cameras lock the account after a few. Pure: the test is passed in.
/// </summary>
public static class CameraBrandProbe
{
    /// <summary>The order of the tries: Dahua (and CP Plus) first, then Hikvision.</summary>
    public static readonly IReadOnlyList<CameraAddressFamily> Order = [CameraAddressFamily.Dahua, CameraAddressFamily.Hikvision];

    public static string FamilyWords(CameraAddressFamily family) =>
        family == CameraAddressFamily.Hikvision ? "Hikvision" : "Dahua / CP Plus";

    /// <summary>"Trying the Dahua / CP Plus address..."</summary>
    public static string TryingWords(CameraAddressFamily family) => $"Trying the {FamilyWords(family)} address...";

    /// <summary>A failed try leaves room for the next address, unless the account was refused or cannot be read.</summary>
    public static bool TryNextAfter(RtspValidationResult result)
    {
        if (result.Success) return false;

        string message = result.Message ?? "";
        bool Has(string text) => message.Contains(text, StringComparison.OrdinalIgnoreCase);

        return !(Has("Authentication failed") || Has("401") || Has("Unauthorized") ||
                 Has("key ring") || Has("cannot be read") || Has("not in the URL query"));
    }

    /// <param name="test">Runs the stream test for one family's address.</param>
    /// <param name="onTry">Told before each try, so the form can say which address it tries.</param>
    public static async Task<BrandProbeOutcome> RunAsync(
        Func<CameraAddressFamily, Task<RtspValidationResult>> test, Func<CameraAddressFamily, Task>? onTry = null)
    {
        RtspValidationResult last = new(false, "Source URL is empty.");
        foreach (var family in Order)
        {
            if (onTry != null) await onTry(family);

            last = await test(family);
            if (last.Success) return new BrandProbeOutcome(family, last, false);
            if (!TryNextAfter(last)) return new BrandProbeOutcome(null, last, true);
        }

        return new BrandProbeOutcome(null, last, false);
    }

    public const string LockoutNote = "Check them before you try again: many cameras lock the account after a few wrong tries.";

    public const string NeitherOpened =
        "Neither the Dahua / CP Plus nor the Hikvision address opened. Choose the brand, or type the full address instead.";

    /// <summary>The outcome in plain words: the brand that worked and the picture, or why the search stopped.</summary>
    public static string Words(BrandProbeOutcome outcome)
    {
        string result = CamerasView.TestResult(outcome.Last, usb: false, usbIndex: null);

        if (outcome.Found is { } family)
            return $"Found: a {FamilyWords(family)} camera. {result}";
        if (outcome.Stopped && result == "The camera refused the account or password.")
            return $"{result} {LockoutNote}";
        if (outcome.Stopped)
            return result;
        return $"{result} {NeitherOpened}";
    }
}
