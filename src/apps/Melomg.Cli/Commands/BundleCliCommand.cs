using System.Text;
using Melomg.Application.Configuration;
using Melomg.Application.Orchestration;
using Melomg.Cli.Abstractions;
using Melomg.Domain.Extraction;

namespace Melomg.Cli.Commands;

public sealed class BundleCliCommand : CliCommand
{
    private const string UsageText =
        "bundle <pdfPath|docId|docId#pN> [-o dir] [--split heading|page|none] [--split-level 1..4] [--folder-threshold 1..4] " +
        "[--heading <query>] [--pages <range|all>] [--no-images] [--asset-layout assigned|bulk] [--table-format image|markdown|both] " +
        "[--format png|jpg] [--dpi 72..600] [--quality 1..100|low|medium|high|max] [--padding 0..100] [--include-caption] [--include-captions] " +
        "[--include-headers] [--no-dehyphenate] [--mask-all] [--mask-match pat] [--mask-style s] [--mask-color #RRGGBB] [--mask-padding 0..20] " +
        "[--tight-label-masks] [--no-masks] [--detect-labels] [--coords] [--tight-bounds] [--contour] [--split-panels] [--preserve-vectors] " +
        "[--meta] [--retain-db] [--offline] [--confidence 0.05..0.99]";

    public BundleCliCommand()
        : base(new CommandDescriptor(
            Verb: "bundle",
            Usage: UsageText,
            Description: "Extracts structured text, images, and tables together into heading-wise or page-wise files/folders with configurable asset routing.",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg bundle ./chapter1.pdf -o ./out --split heading --split-level 2 --asset-layout assigned",
                "melomg bundle ./chapter1.pdf -o ./out --split heading --split-level 1 --asset-layout bulk --table-format both",
                "melomg bundle Doc_2026... -o ./out --split page --coords --split-panels"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "split", "split-level", "folder-threshold", "heading", "pages",
                "no-images", "asset-layout", "table-format",
                "format", "dpi", "quality", "padding",
                "include-caption", "include-captions", "include-headers", "no-dehyphenate",
                "mask-all", "mask-match", "mask-style", "mask-color", "mask-padding", "tight-label-masks",
                "no-masks", "detect-labels", "coords", "tight-bounds", "contour",
                "split-panels", "preserve-vectors", "meta", "retain-db", "offline", "confidence"
            }))
    {
    }

    public sealed class Handler(
        BundleDocumentHandler useCase,
        IDefaultSettingsRepository defaultsRepository) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryGetIntOption(context, "split-level", out var splitLevelOpt, out int slErr))
                return slErr;
            if (!CliCommandHelpers.TryGetIntOption(context, "folder-threshold", out var folderThreshOpt, out int ftErr))
                return ftErr;
            if (!CliCommandHelpers.TryGetIntOption(context, "dpi", out var dpiOpt, out int dpiErr))
                return dpiErr;
            if (!CliCommandHelpers.TryGetIntOption(context, "padding", out var padOpt, out int padErr))
                return padErr;
            if (!CliCommandHelpers.TryGetIntOption(context, "mask-padding", out var maskPadOpt, out int mpErr))
                return mpErr;
            if (!CliCommandHelpers.TryGetDoubleOption(context, "confidence", out var confOpt, out int confErr))
                return confErr;

            var savedDefaults = await defaultsRepository.GetDefaultsAsync(context.CancellationToken);

            context.NamedOptions.TryGetValue("split", out var splitMode);
            context.NamedOptions.TryGetValue("heading", out var headingQuery);
            context.NamedOptions.TryGetValue("pages", out var pages);
            context.NamedOptions.TryGetValue("asset-layout", out var assetLayout);
            context.NamedOptions.TryGetValue("table-format", out var tableFormatOpt);
            context.NamedOptions.TryGetValue("quality", out var qualityOpt);
            context.NamedOptions.TryGetValue("mask-match", out var maskMatch);
            context.NamedOptions.TryGetValue("mask-style", out var maskStyle);
            context.NamedOptions.TryGetValue("mask-color", out var maskColor);

            string format = context.NamedOptions.TryGetValue("format", out var fmt) && !string.IsNullOrWhiteSpace(fmt)
                ? fmt
                : savedDefaults.Format;
            string? effectiveQuality = !string.IsNullOrWhiteSpace(qualityOpt) ? qualityOpt : savedDefaults.Quality;
            int? effectiveDpi = dpiOpt ?? (string.IsNullOrWhiteSpace(qualityOpt) ? savedDefaults.Dpi : null);
            int padding = padOpt ?? savedDefaults.PaddingPx;

            bool includeImages = !context.NamedOptions.ContainsKey("no-images");
            bool includeCaption = context.NamedOptions.ContainsKey("include-caption") || savedDefaults.IncludeCaption;
            bool includeCaptionsInText = context.NamedOptions.ContainsKey("include-captions");
            bool excludeHeadersFooters = !context.NamedOptions.ContainsKey("include-headers") && savedDefaults.ExcludeHeadersFooters;
            bool deHyphenate = !context.NamedOptions.ContainsKey("no-dehyphenate") && savedDefaults.DeHyphenate;
            bool maskAll = context.NamedOptions.ContainsKey("mask-all");
            bool detectLabelsOnly = context.NamedOptions.ContainsKey("detect-labels") ||
                                    (!maskAll && savedDefaults.MaskMode == MaskOutputMode.MetadataOnly);
            bool emitCoords = context.NamedOptions.ContainsKey("coords") || savedDefaults.EmitCoords;
            bool tightBounds = context.NamedOptions.ContainsKey("tight-bounds") || savedDefaults.TightBounds;
            bool tightLabelMasks = context.NamedOptions.ContainsKey("tight-label-masks") || savedDefaults.TightLabelMasks;
            int? effectiveMaskPadding = maskPadOpt ?? (tightLabelMasks ? null : savedDefaults.MaskPaddingPx);
            bool extractContour = context.NamedOptions.ContainsKey("contour") || savedDefaults.ExtractContour;
            bool splitPanels = context.NamedOptions.ContainsKey("split-panels") || savedDefaults.SplitPanels;
            bool preserveVectors = context.NamedOptions.ContainsKey("preserve-vectors") || savedDefaults.PreserveVectors;
            bool includeMetadata = context.NamedOptions.ContainsKey("meta") || savedDefaults.IncludeMetadata;
            bool ignoreSavedMasks = context.NamedOptions.ContainsKey("no-masks");
            bool retainDb = context.NamedOptions.ContainsKey("retain-db");
            bool offline = context.NamedOptions.ContainsKey("offline") || savedDefaults.OfflineByDefault;

            string effectiveMaskStyle = !string.IsNullOrWhiteSpace(maskStyle)
                ? maskStyle
                : Melomg.Domain.Documents.FigureLabelMask.FormatStyle(savedDefaults.MaskStyle);
            string effectiveMaskColor = !string.IsNullOrWhiteSpace(maskColor) ? maskColor : savedDefaults.MaskColorHex;
            string effectiveTableFormat = !string.IsNullOrWhiteSpace(tableFormatOpt)
                ? tableFormatOpt
                : "both";

            Action<string, string, int?, int?, int?>? progressCb = context.GlobalOptions.Progress
                ? (stage, message, current, total, percent) =>
                {
                    var curJson = current.HasValue ? current.Value.ToString() : "null";
                    var totJson = total.HasValue ? total.Value.ToString() : "null";
                    var pctJson = percent.HasValue ? percent.Value.ToString() : "null";
                    var msgEsc = System.Text.Json.JsonEncodedText.Encode(message ?? stage).ToString();
                    var stgEsc = System.Text.Json.JsonEncodedText.Encode(stage ?? "working").ToString();
                    context.Console.Error.WriteLine($"{{\"type\":\"progress\",\"stage\":\"{stgEsc}\",\"current\":{curJson},\"total\":{totJson},\"percent\":{pctJson},\"message\":\"{msgEsc}\"}}");
                }
                : null;

            var res = await useCase.HandleAsync(
                new BundleDocumentCommand(
                    Target: context.PositionalArgs[0],
                    OutputDirectory: context.GlobalOptions.OutputDirectory,
                    SplitMode: string.IsNullOrWhiteSpace(splitMode) ? "heading" : splitMode,
                    SplitLevel: splitLevelOpt ?? 2,
                    FolderThreshold: folderThreshOpt ?? 2,
                    HeadingQuery: headingQuery,
                    Pages: pages,
                    IncludeImages: includeImages,
                    AssetLayout: string.IsNullOrWhiteSpace(assetLayout) ? "assigned" : assetLayout,
                    TableFormat: effectiveTableFormat,
                    Format: format,
                    Dpi: effectiveDpi,
                    Quality: effectiveQuality,
                    PaddingPx: padding,
                    IncludeCaption: includeCaption,
                    IncludeCaptionsInText: includeCaptionsInText,
                    ExcludeHeadersFooters: excludeHeadersFooters,
                    DeHyphenate: deHyphenate,
                    NormalizeLigatures: savedDefaults.NormalizeLigatures,
                    ObfuscateAllLabels: maskAll,
                    ObfuscateLabelPatterns: maskMatch,
                    IgnoreSavedMasks: ignoreSavedMasks,
                    ObfuscateStyle: effectiveMaskStyle,
                    ObfuscateColorHex: effectiveMaskColor,
                    DetectLabelsOnly: detectLabelsOnly,
                    EmitCoords: emitCoords,
                    TightBounds: tightBounds,
                    TightLabelMasks: tightLabelMasks,
                    MaskPaddingPx: effectiveMaskPadding,
                    ExtractContour: extractContour,
                    SplitPanels: splitPanels,
                    PreserveVectors: preserveVectors,
                    IncludeMetadata: includeMetadata,
                    RetainDatabase: retainDb,
                    Offline: offline,
                    ModelPath: context.GlobalOptions.ModelPath,
                    ConfidenceThreshold: confOpt,
                    OnProgress: progressCb),
                context.CancellationToken);

            return CliCommandHelpers.Finish(context, res, v =>
            {
                var sb = new StringBuilder();
                sb.AppendLine($"Bundled {v.SectionCount} section(s), {v.AssetCount} asset(s) (split={v.SplitMode} L{v.SplitLevel}, layout={v.AssetLayout}, tables={v.TableFormat}) -> '{v.OutputDirectory}':");
                foreach (var sec in v.Sections)
                {
                    string kindTag = sec.IsFolder ? "folder" : "file";
                    string parentTag = sec.ParentHeadings.Count > 0 ? $"  [parent: {string.Join(" > ", sec.ParentHeadings)}]" : "";
                    sb.AppendLine($"  [{sec.Index}] ({kindTag}) {sec.ContentPath}  ({sec.BlockCount} blocks, {sec.Assets.Count} asset(s)){parentTag}");
                }
                sb.AppendLine($"Manifest: {v.ManifestPath}");
                return sb.ToString().TrimEnd();
            });
        }
    }
}
