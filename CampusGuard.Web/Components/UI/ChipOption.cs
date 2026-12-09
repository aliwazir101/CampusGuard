namespace CampusGuard.Web.Components.UI;

/// <summary>One choice of <see cref="FilterChips"/>.</summary>
/// <param name="Value">What the page stores for this choice.</param>
/// <param name="Label">The words on the chip.</param>
/// <param name="Count">A number shown after the words, or null for none.</param>
/// <param name="Disabled">The chip cannot be chosen.</param>
/// <param name="DisabledNote">Shown instead of the number on a disabled chip ("none connected yet").</param>
public sealed record ChipOption(
    string Value,
    string Label,
    int? Count = null,
    bool Disabled = false,
    string? DisabledNote = null);
