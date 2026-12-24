using System.Globalization;
using System.Text.RegularExpressions;
using Melomg.Domain.Kernel;

namespace Melomg.Domain.Documents;

public enum FigureSelectorKind
{
    All,
    FigureId,
    FigureIndex,
    Page,
    LiteralNumber,
    Number
}

public sealed record ParsedFigureSelector(
    FigureSelectorKind Kind,
    string RawToken,
    string? Value = null,
    int? IndexOrPage = null);

/// <summary>
/// Parses figure extraction queries and selectors, stripping natural prefixes
/// (Figure, Fig., Diagram, Chart, Plate, Image, leading #) while preserving
/// <c>all</c>, <c>fN</c>, <c>pN</c>, <c>Fig_*</c>, and <c>n:...</c> selectors.
/// </summary>
public static partial class FigureQueryParser
{
    /// <summary>
    /// Expands comma-separated selector tokens and coalesces standalone natural prefix tokens
    /// (e.g. <c>["Fig.", "2.1"]</c> or <c>["Figure", "#2.1"]</c>) with their following number token.
    /// </summary>
    public static IReadOnlyList<string> ExpandAndCoalesceSelectors(IReadOnlyList<string> rawSelectors)
    {
        var split = new List<string>(rawSelectors.Count);
        foreach (var rawToken in rawSelectors)
        {
            if (string.IsNullOrWhiteSpace(rawToken))
                continue;

            foreach (var part in rawToken.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0)
                    split.Add(trimmed);
            }
        }

        if (split.Count <= 1)
            return split;

        var coalesced = new List<string>(split.Count);
        for (int i = 0; i < split.Count; i++)
        {
            string cur = split[i];
            if (IsStandaloneNaturalPrefix(cur) && i + 1 < split.Count)
            {
                string next = split[i + 1];
                if (!IsReservedSelector(next))
                {
                    coalesced.Add($"{cur} {next}");
                    i++;
                    continue;
                }
            }

            coalesced.Add(cur);
        }

        return coalesced;
    }

    /// <summary>
    /// Strips natural visual prefixes and leading '#' markers from a natural figure query
    /// while preserving reserved selectors (<c>all</c>, <c>fN</c>, <c>pN</c>, <c>Fig_*</c>, <c>n:...</c>).
    /// </summary>
    public static string StripNaturalPrefix(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
            return string.Empty;

        string token = rawQuery.Trim();
        if (token.StartsWith("n:", StringComparison.OrdinalIgnoreCase))
            return token;

        string withoutHash = token.StartsWith('#') ? token[1..].TrimStart() : token;
        if (IsReservedSelectorCore(withoutHash))
            return withoutHash;

        string stripped = StripLeadingNaturalPrefixes(withoutHash);
        return stripped;
    }

    /// <summary>
    /// Parses a single selector token into a structured <see cref="ParsedFigureSelector"/>.
    /// </summary>
    public static Result<ParsedFigureSelector> ParseSelector(string? rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return FigureErrors.InvalidAddress(string.Empty, "Figure selector cannot be empty.");

        string original = rawToken.Trim();
        string tok = original.StartsWith('#') ? original[1..].TrimStart() : original;
        if (string.IsNullOrWhiteSpace(tok))
            return FigureErrors.InvalidAddress(original, "Figure selector cannot be empty.");

        if (string.Equals(tok, "all", StringComparison.OrdinalIgnoreCase))
            return new ParsedFigureSelector(FigureSelectorKind.All, original);

        if (tok.StartsWith("Fig_", StringComparison.Ordinal))
            return new ParsedFigureSelector(FigureSelectorKind.FigureId, original, Value: tok);

        var idxMatch = FigureIndexSelectorRegex().Match(tok);
        if (idxMatch.Success)
        {
            if (!int.TryParse(idxMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int figIdx) || figIdx < 1)
                return IndexErrors.OutOfIndexBounds(figIdx, 1, int.MaxValue);
            return new ParsedFigureSelector(FigureSelectorKind.FigureIndex, original, IndexOrPage: figIdx);
        }

        var pageMatch = PageSelectorRegex().Match(tok);
        if (pageMatch.Success)
        {
            if (!int.TryParse(pageMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int pageNum) || pageNum < 1)
                return FigureErrors.InvalidAddress(original, "Page selector 'p<n>' must be a positive 1-based page number.");
            return new ParsedFigureSelector(FigureSelectorKind.Page, original, IndexOrPage: pageNum);
        }

        if (tok.StartsWith("n:", StringComparison.OrdinalIgnoreCase))
        {
            string literal = tok[2..].Trim();
            if (string.IsNullOrWhiteSpace(literal))
                return FigureErrors.InvalidAddress(original, "Figure number selector cannot be empty.");
            return new ParsedFigureSelector(FigureSelectorKind.LiteralNumber, original, Value: literal);
        }

        string stripped = StripLeadingNaturalPrefixes(tok);
        if (string.IsNullOrWhiteSpace(stripped))
            return FigureErrors.InvalidAddress(original, "Figure number selector cannot be empty.");

        return new ParsedFigureSelector(FigureSelectorKind.Number, original, Value: stripped);
    }

    private static bool IsReservedSelector(string token)
    {
        string core = token.StartsWith('#') ? token[1..].TrimStart() : token.Trim();
        return IsReservedSelectorCore(core);
    }

    private static bool IsReservedSelectorCore(string core) =>
        string.Equals(core, "all", StringComparison.OrdinalIgnoreCase) ||
        core.StartsWith("Fig_", StringComparison.Ordinal) ||
        core.StartsWith("n:", StringComparison.OrdinalIgnoreCase) ||
        FigureIndexSelectorRegex().IsMatch(core) ||
        PageSelectorRegex().IsMatch(core);

    private static bool IsStandaloneNaturalPrefix(string token)
    {
        string t = token.Trim();
        if (t == "#")
            return true;

        if (t.StartsWith('#'))
            t = t[1..].TrimStart();

        return StandaloneNaturalPrefixRegex().IsMatch(t);
    }

    private static string StripLeadingNaturalPrefixes(string input)
    {
        string s = input.Trim();
        if (s.StartsWith('#'))
            s = s[1..].TrimStart();

        var m = NaturalPrefixRegex().Match(s);
        if (m.Success)
        {
            string rest = s[m.Length..].TrimStart();
            if (rest.StartsWith('#'))
                rest = rest[1..].TrimStart();
            s = rest;
        }
        else
        {
            var (_, fallbackStripped) = FigureNumberNormalizer.ExtractLeadingPrefix(s);
            if (!string.IsNullOrEmpty(fallbackStripped))
            {
                s = fallbackStripped.StartsWith('#') ? fallbackStripped[1..].TrimStart() : fallbackStripped;
            }
        }

        return s.Trim();
    }

    [GeneratedRegex(@"^f(\d+)$", RegexOptions.Compiled)]
    private static partial Regex FigureIndexSelectorRegex();

    [GeneratedRegex(@"^p(\d+)$", RegexOptions.Compiled)]
    private static partial Regex PageSelectorRegex();

    [GeneratedRegex(
        @"^(?:Figures?|Figs?\.?|Diagrams?|Diags?\.?|Charts?|Graphs?|Plots?|Plates?|Pl\.?|Images?|Imgs?\.?|Illustrations?|Illus\.?|Schemes?|Maps?|Pictures?|Pics?\.?|Exhibits?|Tables?|Tabs?\.?|Tbls?\.?|Text\s+Box(?:es)?|Box(?:es)?|Sidebars?|Callouts?|Equations?|Eqns?\.?|Eqs?\.?|Formulas?|Algorithms?|Algo\.?|Listings?)(?:\s*#|\s*No\.?)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex StandaloneNaturalPrefixRegex();

    [GeneratedRegex(
        @"^(?:Figures?|Figs?\.?|Diagrams?|Diags?\.?|Charts?|Graphs?|Plots?|Plates?|Pl\.?|Images?|Imgs?\.?|Illustrations?|Illus\.?|Schemes?|Maps?|Pictures?|Pics?\.?|Exhibits?|Tables?|Tabs?\.?|Tbls?\.?|Text\s+Box(?:es)?|Box(?:es)?|Sidebars?|Callouts?|Equations?|Eqns?\.?|Eqs?\.?|Formulas?|Algorithms?|Algo\.?|Listings?)(?:\s+|\s*#\s*|\s*No\.?\s*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NaturalPrefixRegex();
}
