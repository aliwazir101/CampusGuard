namespace CampusGuard.Web.Components.UI;

/// <summary>
/// P1: one count of a <see cref="SummaryLine"/>: the number, the words after it
/// ("online", "cameras"), and an optional tone for the number.
/// </summary>
public sealed record TallyPart(int Count, string Words, Tone? Tone = null);

/// <summary>P1: one column of a <see cref="DataTable{TItem}"/>.</summary>
/// <param name="Key">The column's own name, passed back when its head is clicked to sort.</param>
/// <param name="Label">The words in the column head.</param>
/// <param name="Width">A set width ("120px"); null shares the room that is left.</param>
/// <param name="Sortable">The head is a button that sorts by this column.</param>
/// <param name="Hidden">The head is read out but not shown (a column of buttons).</param>
public sealed record DataColumn(string Key, string Label, string? Width = null, bool Sortable = false, bool Hidden = false);

/// <summary>P1: one entry of a <see cref="MoreMenu"/>.</summary>
/// <param name="Label">The words on the entry.</param>
/// <param name="OnChoose">What it does. The menu closes and the focus goes back to its button first.</param>
/// <param name="Risky">Removes or stops something: shown in the danger tone's ink.</param>
/// <param name="Disabled">Shown, but cannot be chosen.</param>
public sealed record MenuAction(string Label, Microsoft.AspNetCore.Components.EventCallback OnChoose, bool Risky = false, bool Disabled = false);
