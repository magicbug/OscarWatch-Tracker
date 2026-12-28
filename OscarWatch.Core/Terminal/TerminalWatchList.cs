using System.Text.RegularExpressions;

namespace OscarWatch.Core.Terminal;

/// <summary>One callsign (or wildcard) the operator wants Terminal to highlight.</summary>
public sealed class TerminalWatchEntry
{
    public string Callsign { get; set; } = "";
    public string Note { get; set; } = "";
}

/// <summary>
/// Callsign watch list matching for Terminal. Strips SSID, AX.25 repeated-marker and portable
/// prefixes or suffixes so <c>G0ABC-7</c>, <c>G0ABC/P</c> and <c>MM/G0ABC</c> match <c>G0ABC</c>.
/// Does not change <see cref="TerminalText.BaseCallsign"/>, which QSO tracking uses.
/// </summary>
public static class TerminalWatchList
{
    public const int MaxNoteLength = 80;
    public const int MaxPatternLength = 16;

    /// <summary>Heard callsign used for watch matching: uppercase, no SSID, no portable affix.</summary>
    public static string NormaliseHeardCall(string? call)
    {
        if (string.IsNullOrWhiteSpace(call))
            return "";

        var c = call.Trim().ToUpperInvariant().TrimEnd('*');
        c = StripPortableAffix(c);
        var dash = c.IndexOf('-');
        if (dash > 0)
            c = c[..dash];
        return c.All(ch => char.IsLetterOrDigit(ch)) ? c : "";
    }

    /// <summary>Watch-list pattern: uppercase, SSID and portable affix stripped, <c>*</c> kept.</summary>
    public static string NormalisePattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return "";

        var c = pattern.Trim().ToUpperInvariant();
        var star = c.Contains('*');
        c = c.Replace("*", "", StringComparison.Ordinal);
        c = StripPortableAffix(c);
        var dash = c.IndexOf('-');
        if (dash > 0)
            c = c[..dash];
        if (c.Length == 0 || c.Length > MaxPatternLength || !c.All(char.IsLetterOrDigit))
            return "";
        return star ? c + "*" : c;
    }

    /// <summary>Exact entry if one matches, otherwise the longest matching wildcard, or null.</summary>
    public static TerminalWatchEntry? Match(string? heard, IEnumerable<TerminalWatchEntry>? entries)
    {
        var call = NormaliseHeardCall(heard);
        if (call.Length == 0 || entries is null)
            return null;

        TerminalWatchEntry? wildcard = null;
        var wildcardLength = -1;
        foreach (var entry in entries)
        {
            if (entry is null)
                continue;
            var pattern = NormalisePattern(entry.Callsign);
            if (pattern.Length == 0)
                continue;
            if (!pattern.Contains('*'))
            {
                if (string.Equals(pattern, call, StringComparison.Ordinal))
                    return entry;
                continue;
            }

            if (WildcardMatch(call, pattern) && pattern.Length > wildcardLength)
            {
                wildcard = entry;
                wildcardLength = pattern.Length;
            }
        }

        return wildcard;
    }

    /// <summary>
    /// WATCH replaces CQ, telemetry, beacon and normal. TO ME, MY TX and MY DIGI stay as they are.
    /// </summary>
    public static bool ShowsWatchTag(TerminalMessageKind kind, bool watched) =>
        watched && kind is not (TerminalMessageKind.ToMe or TerminalMessageKind.MyTx or TerminalMessageKind.MyDigipeated);

    /// <summary>Trim, drop blanks, uppercase patterns, and keep the last note for a duplicate pattern.</summary>
    public static List<TerminalWatchEntry> NormaliseEntries(IEnumerable<TerminalWatchEntry>? entries)
    {
        var result = new List<TerminalWatchEntry>();
        if (entries is null)
            return result;

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null)
                continue;
            var pattern = NormalisePattern(entry.Callsign);
            if (pattern.Length == 0)
                continue;
            var note = (entry.Note ?? "").Trim();
            if (note.Length > MaxNoteLength)
                note = note[..MaxNoteLength];
            var normalised = new TerminalWatchEntry { Callsign = pattern, Note = note };
            if (seen.TryGetValue(pattern, out var index))
                result[index] = normalised;
            else
            {
                seen[pattern] = result.Count;
                result.Add(normalised);
            }
        }

        return result;
    }

    private static string StripPortableAffix(string call)
    {
        if (!call.Contains('/'))
            return call;

        var parts = call.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? best = null;
        foreach (var part in parts)
        {
            var candidate = part;
            var dash = candidate.IndexOf('-');
            if (dash > 0)
                candidate = candidate[..dash];
            if (!LooksLikeHomeCall(candidate))
                continue;
            if (best is null || candidate.Length > best.Length)
                best = candidate;
        }

        return best ?? call.Replace("/", "", StringComparison.Ordinal);
    }

    private static bool LooksLikeHomeCall(string call) =>
        call.Length is >= 3 and <= 7
        && call.Any(char.IsDigit)
        && call.Any(char.IsLetter)
        && call.All(char.IsLetterOrDigit);

    private static bool WildcardMatch(string call, string pattern)
    {
        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + "$";
        return Regex.IsMatch(call, regex, RegexOptions.CultureInvariant);
    }
}

/// <summary>Fires once per watched callsign in the current pass (or once per session when no pass is known).</summary>
public sealed class TerminalWatchPassAlerts
{
    private DateTime? _passStartUtc;
    private readonly HashSet<string> _alerted = new(StringComparer.Ordinal);

    /// <summary>True the first time <paramref name="normalisedCall"/> is seen for this pass start.</summary>
    public bool TryAlert(string normalisedCall, DateTime? passStartUtc)
    {
        if (string.IsNullOrEmpty(normalisedCall))
            return false;
        if (_passStartUtc != passStartUtc)
        {
            _passStartUtc = passStartUtc;
            _alerted.Clear();
        }

        return _alerted.Add(normalisedCall);
    }
}
