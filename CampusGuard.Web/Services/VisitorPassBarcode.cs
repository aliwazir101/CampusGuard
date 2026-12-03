using System.Net;
using System.Text;

namespace CampusGuard.Web.Services;

/// <summary>
/// Small dependency-free Code 39 renderer for the opaque visitor pass code.
/// The generated SVG is suitable for browser print and common 1D scanners.
/// </summary>
public static class VisitorPassBarcode
{
    private static readonly IReadOnlyDictionary<char, string> Patterns =
        new Dictionary<char, string>
        {
            ['0']="nnnwwnwnn", ['1']="wnnwnnnnw", ['2']="nnwwnnnnw", ['3']="wnwwnnnnn",
            ['4']="nnnwwnnnw", ['5']="wnnwwnnnn", ['6']="nnwwwnnnn", ['7']="nnnwnnwnw",
            ['8']="wnnwnnwnn", ['9']="nnwwnnwnn", ['A']="wnnnnwnnw", ['B']="nnwnnwnnw",
            ['C']="wnwnnwnnn", ['D']="nnnnwwnnw", ['E']="wnnnwwnnn", ['F']="nnwnwwnnn",
            ['G']="nnnnnwwnw", ['H']="wnnnnwwnn", ['I']="nnwnnwwnn", ['J']="nnnnwwwnn",
            ['K']="wnnnnnnww", ['L']="nnwnnnnww", ['M']="wnwnnnnwn", ['N']="nnnnwnnww",
            ['O']="wnnnwnnwn", ['P']="nnwnwnnwn", ['Q']="nnnnnnwww", ['R']="wnnnnnwwn",
            ['S']="nnwnnnwwn", ['T']="nnnnwnwwn", ['U']="wwwnnnnnw", ['V']="nwwnnnnnw",
            ['W']="wwwwnnnnn", ['X']="nwnnwnnnw", ['Y']="wwwnwnnnn", ['Z']="nwwnwnnnn",
            ['-']="nwnnnnwnw", ['.']="wwnnnnwnn", ['*']="nwnnwnwnn"
        };

    public static string RenderSvg(string? value)
    {
        string code = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || code.Any(c => !Patterns.ContainsKey(c)))
            return "<svg viewBox='0 0 300 72' role='img' aria-label='Pass code unavailable'></svg>";

        string encoded = "*" + code + "*";
        const int narrow = 2;
        const int wide = 5;
        const int gap = 2;
        int x = 8;
        var bars = new StringBuilder();

        foreach (char ch in encoded)
        {
            string pattern = Patterns[ch];
            for (int i = 0; i < pattern.Length; i++)
            {
                int width = pattern[i] == 'w' ? wide : narrow;
                if (i % 2 == 0)
                    bars.Append($"<rect x='{x}' y='4' width='{width}' height='46' rx='.3'/>");
                x += width;
            }
            x += gap;
        }

        int totalWidth = x + 8;
        string label = WebUtility.HtmlEncode(code);
        return $"<svg viewBox='0 0 {totalWidth} 66' xmlns='http://www.w3.org/2000/svg' role='img' aria-label='Visitor pass {label}'><g fill='#0b1720'>{bars}</g><text x='{totalWidth / 2}' y='61' text-anchor='middle' font-family='Consolas,monospace' font-size='8' fill='#0b1720'>{label}</text></svg>";
    }
}
