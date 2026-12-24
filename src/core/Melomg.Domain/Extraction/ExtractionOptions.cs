using System.Globalization;
using System.Text.RegularExpressions;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Domain.Extraction;

public enum MaskOutputMode { Apply, MetadataOnly }

public enum TableOutputFormat { Image, Markdown, Both }

public enum BundleAssetLayout { Assigned, Bulk }

public sealed record ExtractionOptions(
    string Format,
    int Dpi,
    int PaddingPx,
    bool IncludeCaption = false,
    bool ObfuscateAllLabels = false,
    IReadOnlyList<string>? ObfuscateLabelPatterns = null,
    bool IgnoreSavedMasks = false,
    ObfuscationStyle ObfuscationStyle = ObfuscationStyle.Solid,
    string ObfuscationColorHex = FigureLabelMask.DefaultSolidColorHex,
    int Quality = ExtractionOptions.DefaultQuality,
    bool IncludeMetadata = false,
    bool EmitManifest = false,
    MaskOutputMode MaskMode = MaskOutputMode.Apply,
    bool TightBounds = false,
    bool ExtractContour = false,
    TableOutputFormat TableFormat = TableOutputFormat.Image,
    bool EmitCoords = false,
    bool TightLabelMasks = false,
    int MaskPaddingPx = ExtractionOptions.DefaultMaskPaddingPx,
    bool SplitPanels = false,
    bool PreserveVectors = false)
{
    public const int DefaultDpi = 150;
    public const int DefaultPaddingPx = 8;
    public const int DefaultQuality = 90;
    public const int DefaultMaskPaddingPx = 1;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    public static Result<ExtractionOptions> Create(
        string? format = "png",
        int? dpi = null,
        int paddingPx = DefaultPaddingPx,
        bool includeCaption = false,
        bool obfuscateAllLabels = false,
        string? obfuscateLabelPatterns = null,
        bool ignoreSavedMasks = false,
        string? obfuscateStyle = null,
        string? obfuscateColorHex = null,
        string? quality = null,
        bool includeMetadata = false,
        bool emitManifest = false,
        bool detectLabelsOnly = false,
        bool tightBounds = false,
        bool extractContour = false,
        string? tableFormat = null,
        bool emitCoords = false,
        bool tightLabelMasks = false,
        int? maskPaddingPx = null,
        bool splitPanels = false,
        bool preserveVectors = false)
    {
        var baseRes = ValidateFormatQualityAndDpi(format, dpi, quality);
        if (!baseRes.IsSuccess) return baseRes.Error!;
        var (normalizedFormat, effectiveDpi, resolvedQuality) = baseRes.Value;

        if (paddingPx < 0 || paddingPx > 100)
            return FigureErrors.InvalidPadding(paddingPx);

        int resolvedMaskPadding = maskPaddingPx ?? (tightLabelMasks ? 0 : DefaultMaskPaddingPx);
        if (resolvedMaskPadding < 0 || resolvedMaskPadding > 20)
            return FigureErrors.InvalidMaskPadding(resolvedMaskPadding);

        var resolvedTableFormat = TableOutputFormat.Image;
        if (!string.IsNullOrWhiteSpace(tableFormat) && !TryParseTableFormat(tableFormat, out resolvedTableFormat))
            return FigureErrors.InvalidTableFormat(tableFormat);

        var parsedStyle = ObfuscationStyle.Solid;
        if (!string.IsNullOrWhiteSpace(obfuscateStyle) && !FigureLabelMask.TryParseStyle(obfuscateStyle, out parsedStyle))
            return FigureErrors.InvalidObfuscationStyle(obfuscateStyle);

        string resolvedColor = FigureLabelMask.DefaultSolidColorHex;
        if (!string.IsNullOrWhiteSpace(obfuscateColorHex) && !FigureLabelMask.TryNormalizeColorHex(obfuscateColorHex, out resolvedColor))
            return FigureErrors.InvalidColorHex(obfuscateColorHex);

        bool explicitApplyMasking = obfuscateAllLabels || !string.IsNullOrWhiteSpace(obfuscateLabelPatterns);
        var maskMode = (detectLabelsOnly || (emitCoords && !explicitApplyMasking))
            ? MaskOutputMode.MetadataOnly
            : MaskOutputMode.Apply;

        return new ExtractionOptions(
            normalizedFormat, effectiveDpi, paddingPx, includeCaption, obfuscateAllLabels || detectLabelsOnly || emitCoords,
            ParsePatterns(obfuscateLabelPatterns), ignoreSavedMasks, parsedStyle, resolvedColor, resolvedQuality,
            includeMetadata, emitManifest, maskMode, tightBounds, extractContour,
            resolvedTableFormat, emitCoords, tightLabelMasks, resolvedMaskPadding, splitPanels, preserveVectors);
    }

    public static bool TryParseTableFormat(string? raw, out TableOutputFormat tableFormat)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            tableFormat = TableOutputFormat.Image;
            return false;
        }

        (bool ok, tableFormat) = raw.Trim().ToLowerInvariant() switch
        {
            "image" => (true, TableOutputFormat.Image),
            "markdown" => (true, TableOutputFormat.Markdown),
            "both" => (true, TableOutputFormat.Both),
            _ => (false, TableOutputFormat.Image)
        };
        return ok;
    }

    public static string FormatTableFormat(TableOutputFormat format) => format switch
    {
        TableOutputFormat.Markdown => "markdown",
        TableOutputFormat.Both => "both",
        _ => "image"
    };

    public static bool TryParseAssetLayout(string? raw, out BundleAssetLayout layout)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            layout = BundleAssetLayout.Assigned;
            return false;
        }

        (bool ok, layout) = raw.Trim().ToLowerInvariant() switch
        {
            "assigned" => (true, BundleAssetLayout.Assigned),
            "bulk" => (true, BundleAssetLayout.Bulk),
            _ => (false, BundleAssetLayout.Assigned)
        };
        return ok;
    }

    public static string FormatAssetLayout(BundleAssetLayout layout) =>
        layout == BundleAssetLayout.Bulk ? "bulk" : "assigned";

    internal static Result<(string Format, int Dpi, int Quality)> ValidateFormatQualityAndDpi(string? format, int? dpi, string? quality)
    {
        var normalizedFormat = string.IsNullOrWhiteSpace(format) ? "png" : format.Trim().ToLowerInvariant();
        if (normalizedFormat is not ("png" or "jpg"))
            return FigureErrors.InvalidFormat(format ?? string.Empty);

        if (!TryParseQualitySpec(quality, out int resolvedQuality, out int? presetDefaultDpi))
            return FigureErrors.InvalidQuality(quality ?? string.Empty);

        int effectiveDpi = dpi ?? presetDefaultDpi ?? DefaultDpi;
        if (effectiveDpi is < 72 or > 600)
            return FigureErrors.InvalidDpi(effectiveDpi);

        return (normalizedFormat, effectiveDpi, resolvedQuality);
    }

    public static bool TryParseQualitySpec(string? raw, out int quality, out int? presetDefaultDpi)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            quality = DefaultQuality;
            presetDefaultDpi = null;
            return true;
        }

        var trimmed = raw.Trim().ToLowerInvariant();
        (quality, presetDefaultDpi) = trimmed switch
        {
            "low" => (55, (int?)96),
            "medium" => (78, (int?)150),
            "high" => (92, (int?)240),
            "max" => (100, (int?)300),
            _ => (-1, (int?)null)
        };
        if (quality > 0) return true;

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numeric) && numeric is >= 1 and <= 100)
        {
            quality = numeric;
            return true;
        }

        quality = DefaultQuality;
        return false;
    }

    public static IReadOnlyList<string> ParsePatterns(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        var parts = new List<string>();
        int start = 0, braceDepth = 0, bracketDepth = 0, parenDepth = 0;
        bool escaped = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (escaped) { escaped = false; continue; }
            if (c == '\\') { escaped = true; continue; }
            if (c == '[') bracketDepth++;
            else if (c == ']' && bracketDepth > 0) bracketDepth--;
            else if (bracketDepth == 0)
            {
                if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0) braceDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == ',' && braceDepth == 0 && parenDepth == 0)
                {
                    var item = raw[start..i].Trim();
                    if (item.Length > 0) parts.Add(item);
                    start = i + 1;
                }
            }
        }
        var tail = raw[start..].Trim();
        if (tail.Length > 0) parts.Add(tail);
        return parts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool MatchesAnyPattern(string text, IReadOnlyList<string> patterns)
    {
        if (string.IsNullOrWhiteSpace(text) || patterns.Count == 0) return false;

        foreach (var pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern)) continue;

            bool hasRegexMeta = pattern.IndexOfAny(['^', '$', '(', ')', '[', ']', '{', '}', '\\', '+', '|']) >= 0;
            bool hasGlob = pattern.Contains('*') || pattern.Contains('?');

            if (hasGlob && !hasRegexMeta)
            {
                string globRegex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                try
                {
                    if (Regex.IsMatch(text, globRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout))
                        return true;
                }
                catch (RegexMatchTimeoutException) { }
            }
            else if (hasRegexMeta)
            {
                try
                {
                    if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout))
                        return true;
                }
                catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { }
            }

            if (text.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}

public sealed record RenderPageOptions(string Format, int Dpi, bool Overlay, int Quality = ExtractionOptions.DefaultQuality)
{
    public static Result<RenderPageOptions> Create(string? format = "png", int? dpi = null, bool overlay = false, string? quality = null)
    {
        var baseRes = ExtractionOptions.ValidateFormatQualityAndDpi(format, dpi, quality);
        if (!baseRes.IsSuccess) return baseRes.Error!;
        var (normalizedFormat, effectiveDpi, resolvedQuality) = baseRes.Value;
        return new RenderPageOptions(normalizedFormat, effectiveDpi, overlay, resolvedQuality);
    }
}
