using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Kernel;
using Melomg.Domain.Models;

namespace Melomg.Domain.Configuration;

/// <summary>
/// Persisted default settings profile for extraction, masking, text extraction, and runtime behavior.
/// Encapsulated domain entity (private constructor, non-public setters).
/// </summary>
public sealed class MelomgDefaultsProfile
{
    private MelomgDefaultsProfile(
        string format,
        int dpi,
        string quality,
        int paddingPx,
        bool includeCaption,
        bool includeMetadata,
        bool emitManifest,
        bool tightBounds,
        bool extractContour,
        ObfuscationStyle maskStyle,
        string maskColorHex,
        MaskOutputMode maskMode,
        bool preferPolygonMasks,
        string defaultProvider,
        bool autoInstallRuntime,
        bool offlineByDefault,
        string textFormat,
        bool excludeHeadersFooters,
        bool deHyphenate,
        bool normalizeLigatures,
        bool tightLabelMasks,
        int maskPaddingPx,
        bool emitCoords,
        TableOutputFormat tableFormat,
        bool splitPanels,
        bool preserveVectors)
    {
        Format = format;
        Dpi = dpi;
        Quality = quality;
        PaddingPx = paddingPx;
        IncludeCaption = includeCaption;
        IncludeMetadata = includeMetadata;
        EmitManifest = emitManifest;
        TightBounds = tightBounds;
        ExtractContour = extractContour;
        MaskStyle = maskStyle;
        MaskColorHex = maskColorHex;
        MaskMode = maskMode;
        PreferPolygonMasks = preferPolygonMasks;
        DefaultProvider = defaultProvider;
        AutoInstallRuntime = autoInstallRuntime;
        OfflineByDefault = offlineByDefault;
        TextFormat = textFormat;
        ExcludeHeadersFooters = excludeHeadersFooters;
        DeHyphenate = deHyphenate;
        NormalizeLigatures = normalizeLigatures;
        TightLabelMasks = tightLabelMasks;
        MaskPaddingPx = maskPaddingPx;
        EmitCoords = emitCoords;
        TableFormat = tableFormat;
        SplitPanels = splitPanels;
        PreserveVectors = preserveVectors;
    }

    public string Format { get; private set; }
    public int Dpi { get; private set; }
    public string Quality { get; private set; }
    public int PaddingPx { get; private set; }
    public bool IncludeCaption { get; private set; }
    public bool IncludeMetadata { get; private set; }
    public bool EmitManifest { get; private set; }
    public bool TightBounds { get; private set; }
    public bool ExtractContour { get; private set; }
    public ObfuscationStyle MaskStyle { get; private set; }
    public string MaskColorHex { get; private set; }
    public MaskOutputMode MaskMode { get; private set; }
    public bool PreferPolygonMasks { get; private set; }
    public string DefaultProvider { get; private set; }
    public bool AutoInstallRuntime { get; private set; }
    public bool OfflineByDefault { get; private set; }
    public string TextFormat { get; private set; }
    public bool ExcludeHeadersFooters { get; private set; }
    public bool DeHyphenate { get; private set; }
    public bool NormalizeLigatures { get; private set; }
    public bool TightLabelMasks { get; private set; }
    public int MaskPaddingPx { get; private set; }
    public bool EmitCoords { get; private set; }
    public TableOutputFormat TableFormat { get; private set; }
    public bool SplitPanels { get; private set; }
    public bool PreserveVectors { get; private set; }

    public static MelomgDefaultsProfile CreateDefault() => new(
        format: "png",
        dpi: ExtractionOptions.DefaultDpi,
        quality: "90",
        paddingPx: ExtractionOptions.DefaultPaddingPx,
        includeCaption: false,
        includeMetadata: false,
        emitManifest: false,
        tightBounds: false,
        extractContour: false,
        maskStyle: ObfuscationStyle.Solid,
        maskColorHex: FigureLabelMask.DefaultSolidColorHex,
        maskMode: MaskOutputMode.Apply,
        preferPolygonMasks: true,
        defaultProvider: "directml",
        autoInstallRuntime: true,
        offlineByDefault: false,
        textFormat: "markdown",
        excludeHeadersFooters: true,
        deHyphenate: true,
        normalizeLigatures: true,
        tightLabelMasks: false,
        maskPaddingPx: ExtractionOptions.DefaultMaskPaddingPx,
        emitCoords: false,
        tableFormat: TableOutputFormat.Image,
        splitPanels: false,
        preserveVectors: false);

    public static MelomgDefaultsProfile Rehydrate(
        string? format, int dpi, string? quality, int paddingPx,
        bool includeCaption, bool includeMetadata, bool emitManifest, bool tightBounds, bool extractContour,
        string? maskStyle, string? maskColorHex, string? maskMode, bool preferPolygonMasks,
        string? defaultProvider, bool autoInstallRuntime, bool offlineByDefault,
        string? textFormat, bool excludeHeadersFooters, bool deHyphenate, bool normalizeLigatures,
        bool tightLabelMasks = false, int maskPaddingPx = ExtractionOptions.DefaultMaskPaddingPx,
        bool emitCoords = false, string? tableFormat = null, bool splitPanels = false, bool preserveVectors = false)
    {
        var profile = CreateDefault();
        _ = profile.ApplyPatch(
            format, dpi, quality, paddingPx,
            includeCaption, includeMetadata, emitManifest, tightBounds, extractContour,
            maskStyle, maskColorHex, maskMode, preferPolygonMasks,
            defaultProvider, autoInstallRuntime, offlineByDefault,
            textFormat, excludeHeadersFooters, deHyphenate, normalizeLigatures,
            tightLabelMasks, maskPaddingPx, emitCoords, tableFormat, splitPanels, preserveVectors);
        return profile;
    }

    public Result ApplyPatch(
        string? format = null,
        int? dpi = null,
        string? quality = null,
        int? paddingPx = null,
        bool? includeCaption = null,
        bool? includeMetadata = null,
        bool? emitManifest = null,
        bool? tightBounds = null,
        bool? extractContour = null,
        string? maskStyle = null,
        string? maskColorHex = null,
        string? maskMode = null,
        bool? preferPolygonMasks = null,
        string? defaultProvider = null,
        bool? autoInstallRuntime = null,
        bool? offlineByDefault = null,
        string? textFormat = null,
        bool? excludeHeadersFooters = null,
        bool? deHyphenate = null,
        bool? normalizeLigatures = null,
        bool? tightLabelMasks = null,
        int? maskPaddingPx = null,
        bool? emitCoords = null,
        string? tableFormat = null,
        bool? splitPanels = null,
        bool? preserveVectors = null)
    {
        string nextFormat = Format;
        if (!string.IsNullOrWhiteSpace(format))
        {
            nextFormat = format.Trim().ToLowerInvariant();
            if (nextFormat is not ("png" or "jpg"))
                return FigureErrors.InvalidFormat(format);
        }

        int nextDpi = dpi ?? Dpi;
        if (nextDpi is < 72 or > 600)
            return FigureErrors.InvalidDpi(nextDpi);

        string nextQuality = Quality;
        if (!string.IsNullOrWhiteSpace(quality))
        {
            if (!ExtractionOptions.TryParseQualitySpec(quality, out _, out _))
                return FigureErrors.InvalidQuality(quality);
            nextQuality = quality.Trim().ToLowerInvariant();
        }

        int nextPadding = paddingPx ?? PaddingPx;
        if (nextPadding is < 0 or > 100)
            return FigureErrors.InvalidPadding(nextPadding);

        var nextMaskStyle = MaskStyle;
        if (!string.IsNullOrWhiteSpace(maskStyle))
        {
            if (!FigureLabelMask.TryParseStyle(maskStyle, out nextMaskStyle))
                return FigureErrors.InvalidObfuscationStyle(maskStyle);
        }

        string nextMaskColor = MaskColorHex;
        if (!string.IsNullOrWhiteSpace(maskColorHex))
        {
            if (!FigureLabelMask.TryNormalizeColorHex(maskColorHex, out nextMaskColor))
                return FigureErrors.InvalidColorHex(maskColorHex);
        }

        var nextMaskMode = MaskMode;
        if (!string.IsNullOrWhiteSpace(maskMode))
        {
            var m = maskMode.Trim().ToLowerInvariant();
            if (m == "apply") nextMaskMode = MaskOutputMode.Apply;
            else if (m == "metadata-only") nextMaskMode = MaskOutputMode.MetadataOnly;
            else return new Error("Config.InvalidMaskMode", $"Mask mode '{maskMode}' must be 'apply' or 'metadata-only'.", ErrorType.Validation);
        }

        string nextProvider = DefaultProvider;
        if (!string.IsNullOrWhiteSpace(defaultProvider))
        {
            nextProvider = defaultProvider.Trim().ToLowerInvariant();
            if (nextProvider is not ("directml" or "cpu"))
                return RuntimeErrors.InvalidProvider(defaultProvider);
        }

        string nextTextFormat = TextFormat;
        if (!string.IsNullOrWhiteSpace(textFormat))
        {
            nextTextFormat = textFormat.Trim().ToLowerInvariant();
            if (nextTextFormat is not ("markdown" or "json"))
                return new Error("Text.InvalidFormat", $"Text format '{textFormat}' must be 'markdown' or 'json'.", ErrorType.Validation);
        }

        int nextMaskPadding = maskPaddingPx ?? MaskPaddingPx;
        if (nextMaskPadding is < 0 or > 20)
            return FigureErrors.InvalidMaskPadding(nextMaskPadding);

        var nextTableFormat = TableFormat;
        if (!string.IsNullOrWhiteSpace(tableFormat))
        {
            if (!ExtractionOptions.TryParseTableFormat(tableFormat, out nextTableFormat))
                return FigureErrors.InvalidTableFormat(tableFormat);
        }

        Format = nextFormat;
        Dpi = nextDpi;
        Quality = nextQuality;
        PaddingPx = nextPadding;
        if (includeCaption.HasValue) IncludeCaption = includeCaption.Value;
        if (includeMetadata.HasValue) IncludeMetadata = includeMetadata.Value;
        if (emitManifest.HasValue) EmitManifest = emitManifest.Value;
        if (tightBounds.HasValue) TightBounds = tightBounds.Value;
        if (extractContour.HasValue) ExtractContour = extractContour.Value;
        MaskStyle = nextMaskStyle;
        MaskColorHex = nextMaskColor;
        MaskMode = nextMaskMode;
        if (preferPolygonMasks.HasValue) PreferPolygonMasks = preferPolygonMasks.Value;
        DefaultProvider = nextProvider;
        if (autoInstallRuntime.HasValue) AutoInstallRuntime = autoInstallRuntime.Value;
        if (offlineByDefault.HasValue) OfflineByDefault = offlineByDefault.Value;
        TextFormat = nextTextFormat;
        if (excludeHeadersFooters.HasValue) ExcludeHeadersFooters = excludeHeadersFooters.Value;
        if (deHyphenate.HasValue) DeHyphenate = deHyphenate.Value;
        if (normalizeLigatures.HasValue) NormalizeLigatures = normalizeLigatures.Value;
        if (tightLabelMasks.HasValue) TightLabelMasks = tightLabelMasks.Value;
        MaskPaddingPx = nextMaskPadding;
        if (emitCoords.HasValue) EmitCoords = emitCoords.Value;
        TableFormat = nextTableFormat;
        if (splitPanels.HasValue) SplitPanels = splitPanels.Value;
        if (preserveVectors.HasValue) PreserveVectors = preserveVectors.Value;

        return Result.Success();
    }
}
