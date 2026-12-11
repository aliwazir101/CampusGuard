using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Services;

namespace CampusGuard.Web.Components.Common;

/// <summary>
/// UI-PLAN P0: the rules of a toast (ToastContainer.razor). Each of the four
/// kinds takes the tone of its meaning, and only an error is read out at once.
/// </summary>
public static class ToastView
{
    /// <summary>How long a toast stays before it fades, as before.</summary>
    public static readonly TimeSpan ShownFor = TimeSpan.FromSeconds(4);

    public static Tone ToneOf(ToastSeverity severity) => severity switch
    {
        ToastSeverity.Success => Tone.Success,
        ToastSeverity.Warning => Tone.Warning,
        ToastSeverity.Error => Tone.Danger,
        _ => Tone.Info
    };

    /// <summary>An error interrupts (role="alert"); the others wait their turn in the stack's polite live region.</summary>
    public static bool IsUrgent(ToastSeverity severity) => severity == ToastSeverity.Error;
}
