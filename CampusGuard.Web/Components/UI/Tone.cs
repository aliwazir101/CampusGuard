namespace CampusGuard.Web.Components.UI;

/// <summary>
/// UI-2: the one list of meaning colours for the shared components. One
/// colour, one meaning, as in the UI-1 shell tokens: red and amber are never
/// decoration.
/// </summary>
public enum Tone
{
    /// <summary>Blue: information, something recognised, something you can act on.</summary>
    Info,

    /// <summary>Green: it worked (entry granted, online).</summary>
    Success,

    /// <summary>Amber: needs a look, not urgent (unknown face, needs review).</summary>
    Warning,

    /// <summary>Red: needs a person now (watchlist, denied, failure).</summary>
    Danger,

    /// <summary>Slate: a device or service matter.</summary>
    Device,

    /// <summary>Indigo: a plate read.</summary>
    Plate,

    /// <summary>Sky blue: an exit.</summary>
    Exit,

    /// <summary>Grey: anything without a meaning of its own (WATCH-1: an unknown face).</summary>
    Neutral,

    /// <summary>WATCH-1: purple, a VIP.</summary>
    Vip
}

/// <summary>
/// Maps a <see cref="Tone"/> to the UI-1 tokens
/// (<c>wwwroot/css/campusguard-ui1-shell.css</c>): a fill for white text
/// (<c>--ui-tone-*-fill</c>, 4.5:1 or better in both themes), an ink for
/// text on a page surface, and (UI-T) the tint and the line of a pill
/// (<c>--ui-tone-*-tint</c>, <c>--ui-tone-*-line</c>). Components read them
/// through four local variables, <c>--uic-fill</c>, <c>--uic-ink</c>,
/// <c>--uic-tint</c> and <c>--uic-line</c>, set by <see cref="Style"/>.
/// </summary>
public static class Tones
{
    /// <summary>The tone's lower-case word ("info", "plate" ...).</summary>
    public static string Key(this Tone tone) => tone switch
    {
        Tone.Info => "info",
        Tone.Success => "success",
        Tone.Warning => "warning",
        Tone.Danger => "danger",
        Tone.Device => "device",
        Tone.Plate => "plate",
        Tone.Exit => "exit",
        Tone.Vip => "vip",
        _ => "neutral"
    };

    /// <summary>The token of the fill that sits under white text.</summary>
    public static string FillToken(this Tone tone) => $"--ui-tone-{tone.Key()}-fill";

    /// <summary>The token of the same meaning as text on a page surface.</summary>
    public static string InkToken(this Tone tone) => tone switch
    {
        Tone.Info => "--ui-action",
        Tone.Success => "--ui-ok",
        Tone.Warning => "--ui-review",
        Tone.Danger => "--ui-critical",
        Tone.Device => "--ui-device",
        Tone.Plate => "--ui-plate",
        Tone.Exit => "--ui-exit",
        Tone.Vip => "--ui-vip",
        _ => "--ui-text-2"
    };

    /// <summary>The token of the tone's light ground under its ink (a pill).</summary>
    public static string TintToken(this Tone tone) => $"--ui-tone-{tone.Key()}-tint";

    /// <summary>The token of the thin line around that ground.</summary>
    public static string LineToken(this Tone tone) => $"--ui-tone-{tone.Key()}-line";

    /// <summary>An inline style that hands the tone's tokens to the element and its children.</summary>
    public static string Style(this Tone tone) =>
        $"--uic-fill: var({tone.FillToken()}); --uic-ink: var({tone.InkToken()}); " +
        $"--uic-tint: var({tone.TintToken()}); --uic-line: var({tone.LineToken()});";
}
