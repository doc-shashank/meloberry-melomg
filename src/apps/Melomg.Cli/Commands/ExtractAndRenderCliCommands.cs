using System.Globalization;
using System.Text;
using Melomg.Application.Configuration;
using Melomg.Application.Documents;
using Melomg.Application.Extraction;
using Melomg.Application.Orchestration;
using Melomg.Cli.Abstractions;
using Melomg.Domain.Extraction;

namespace Melomg.Cli.Commands;

public sealed class ExtractCliCommand : CliCommand
{
    private const string UsageText = "extract <addr|pdfPath> [nums|all...] [-o dir] [--format png|jpg] [--dpi 72..600] [--quality 1..100|low|medium|high|max] [--padding 0..100] [--include-caption] [--mask-all] [--mask-match pat] [--mask-style solid|blur|pixelate|whiteout] [--mask-color #RRGGBB] [--mask-padding 0..20] [--tight-label-masks] [--no-masks] [--detect-labels] [--coords] [--table-format image|markdown|both] [--split-panels] [--preserve-vectors] [--tight-bounds] [--contour] [--meta] [--manifest] [--keep-overlay] [--retain-db] [--offline] [--quiet] [--verbose] [--confidence 0.05..0.99]";

    public ExtractCliCommand()
        : base(new CommandDescriptor(
            Verb: "extract",
            Usage: UsageText,
            Description: "Renders PDF page regions and crops figures, diagrams, charts, tables, formulas, boxes, and algorithms (plus table Markdown, coords sidecars, sub-panels, and raw vector SVGs).",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg extract Doc_2026...#2.1 -o ./assets --quality high",
                "melomg extract Doc_2026... all -o ./assets --table-format both --coords --manifest",
                "melomg extract ./paper.pdf 2.1 -o ./assets --split-panels --preserve-vectors",
                "melomg extract Doc_2026... all -o ./assets --mask-all --tight-label-masks --mask-style blur"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "format", "dpi", "quality", "padding",
                "include-caption", "mask-all", "mask-match", "mask-style", "mask-color", "mask-padding", "tight-label-masks",
                "no-masks", "detect-labels", "coords", "table-format", "split-panels", "preserve-vectors",
                "tight-bounds", "contour", "meta", "manifest",
                "keep-overlay", "retain-db", "offline", "quiet", "verbose", "confidence"
            }))
    {
    }

    public sealed class Handler(
        ExtractFiguresHandler useCase,
        IDefaultSettingsRepository defaultsRepository) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryGetIntOption(context, "dpi", out var dpiOpt, out int dpiErr))
                return dpiErr;
            if (!CliCommandHelpers.TryGetIntOption(context, "padding", out var padOpt, out int padErr))
                return padErr;
            if (!CliCommandHelpers.TryGetIntOption(context, "mask-padding", out var maskPadOpt, out int mpErr))
                return mpErr;
            if (!CliCommandHelpers.TryGetDoubleOption(context, "confidence", out var confOpt, out int confErr))
                return confErr;

            var savedDefaults = await defaultsRepository.GetDefaultsAsync(context.CancellationToken);

            string format = context.NamedOptions.TryGetValue("format", out var fmt) && !string.IsNullOrWhiteSpace(fmt)
                ? fmt
                : savedDefaults.Format;
            context.NamedOptions.TryGetValue("quality", out var qualityOpt);
            string? effectiveQuality = !string.IsNullOrWhiteSpace(qualityOpt) ? qualityOpt : savedDefaults.Quality;
            int? effectiveDpi = dpiOpt ?? (string.IsNullOrWhiteSpace(qualityOpt) ? savedDefaults.Dpi : null);
            int padding = padOpt ?? savedDefaults.PaddingPx;
            bool includeCaption = context.NamedOptions.ContainsKey("include-caption") || savedDefaults.IncludeCaption;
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
            context.NamedOptions.TryGetValue("table-format", out var tableFmtOpt);
            string effectiveTableFormat = !string.IsNullOrWhiteSpace(tableFmtOpt)
                ? tableFmtOpt
                : ExtractionOptions.FormatTableFormat(savedDefaults.TableFormat);
            bool ignoreSavedMasks = context.NamedOptions.ContainsKey("no-masks");
            bool includeMetadata = context.NamedOptions.ContainsKey("meta") || savedDefaults.IncludeMetadata;
            bool keepOverlay = context.NamedOptions.ContainsKey("keep-overlay");
            bool retainDb = context.NamedOptions.ContainsKey("retain-db");
            bool offline = context.NamedOptions.ContainsKey("offline") || savedDefaults.OfflineByDefault;
            bool emitManifest = context.NamedOptions.ContainsKey("manifest") || savedDefaults.EmitManifest;
            bool quiet = context.NamedOptions.ContainsKey("quiet");
            bool verbose = context.NamedOptions.ContainsKey("verbose");
            context.NamedOptions.TryGetValue("mask-match", out var maskPatterns);
            context.NamedOptions.TryGetValue("mask-style", out var maskStyle);
            string effectiveMaskStyle = !string.IsNullOrWhiteSpace(maskStyle) ? maskStyle : Melomg.Domain.Documents.FigureLabelMask.FormatStyle(savedDefaults.MaskStyle);
            context.NamedOptions.TryGetValue("mask-color", out var maskColor);
            string effectiveMaskColor = !string.IsNullOrWhiteSpace(maskColor) ? maskColor : savedDefaults.MaskColorHex;

            string target = context.PositionalArgs[0];
            var selectors = context.PositionalArgs.Count > 1
                ? context.PositionalArgs.Skip(1).ToList()
                : null;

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
                new ExtractFiguresCommand(
                    target,
                    selectors,
                    context.GlobalOptions.OutputDirectory,
                    format,
                    effectiveDpi,
                    padding,
                    includeCaption,
                    maskAll,
                    maskPatterns,
                    ignoreSavedMasks,
                    effectiveMaskStyle,
                    effectiveMaskColor,
                    effectiveQuality,
                    includeMetadata,
                    keepOverlay,
                    retainDb,
                    offline,
                    context.GlobalOptions.ModelPath,
                    confOpt,
                    EmitManifest: emitManifest,
                    Quiet: quiet,
                    Verbose: verbose,
                    OnProgress: progressCb,
                    DetectLabelsOnly: detectLabelsOnly,
                    TightBounds: tightBounds,
                    ExtractContour: extractContour,
                    TableFormat: effectiveTableFormat,
                    EmitCoords: emitCoords,
                    TightLabelMasks: tightLabelMasks,
                    MaskPaddingPx: effectiveMaskPadding,
                    SplitPanels: splitPanels,
                    PreserveVectors: preserveVectors),
                context.CancellationToken);

            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            var sb = new StringBuilder();
            string capTag = v.IncludeCaption ? ", +caption" : "";
            string reusedTag = v.ReusedExisting == true ? ", reused" : "";
            sb.AppendLine($"Extracted {v.ExtractedCount} figure(s) ({v.Format.ToUpperInvariant()} @ {v.Dpi} DPI, q={v.Quality}, pad={v.PaddingPx}px{capTag}, engine={v.RenderEngine}{reusedTag}) -> '{v.OutputDirectory}':");
            if (v.Artifacts is not null)
            {
                foreach (var art in v.Artifacts)
                {
                    string numTag = string.IsNullOrWhiteSpace(art.FigureNumber) ? $"#f{art.Index}" : $"#{art.FigureNumber}";
                    string maskTag = art.AppliedMasks.Count > 0 ? $", {art.AppliedMasks.Count} mask(s)" : "";
                    string primaryOut = !string.IsNullOrWhiteSpace(art.OutputImagePath)
                        ? art.OutputImagePath
                        : (art.OutputMarkdownPath ?? string.Empty);
                    string extras = string.Join("",
                        new[]
                        {
                            !string.IsNullOrWhiteSpace(art.OutputImagePath) && !string.IsNullOrWhiteSpace(art.OutputMarkdownPath) ? $" +md:{art.OutputMarkdownPath}" : "",
                            !string.IsNullOrWhiteSpace(art.CoordsJsonPath) ? $" +coords:{art.CoordsJsonPath}" : "",
                            !string.IsNullOrWhiteSpace(art.VectorSvgPath) ? $" +svg:{art.VectorSvgPath}" : ""
                        });
                    if (verbose)
                    {
                        string catTag = string.IsNullOrWhiteSpace(art.Category) ? "" : $", {art.Category}";
                        string confTag = art.Confidence > 0 ? $", conf={art.Confidence:F2}" : "";
                        string capPreview = string.IsNullOrWhiteSpace(art.Caption)
                            ? ""
                            : $"  \"{(art.Caption.Length > 80 ? art.Caption[..80] + "..." : art.Caption)}\"";
                        sb.AppendLine($"  {numTag,-8} {art.FigureId} (p{art.PageNumber}, {art.PixelWidth}x{art.PixelHeight}px, {art.FileSizeBytes} B{catTag}{confTag}{maskTag}) -> {primaryOut}{extras}{capPreview}");
                    }
                    else
                    {
                        sb.AppendLine($"  {numTag,-8} {art.FigureId} (p{art.PageNumber}, {art.PixelWidth}x{art.PixelHeight}px, {art.FileSizeBytes} B{maskTag}) -> {primaryOut}{extras}");
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(v.ManifestPath))
                sb.AppendLine($"Manifest: {v.ManifestPath}");
            if (v.CleanedOverlayCount > 0)
                sb.AppendLine($"Cleaned {v.CleanedOverlayCount} QA overlay file(s).");

            CliCommandHelpers.WriteOutput(context, v, sb.ToString().TrimEnd());
            return ExitCodes.Success;
        }
    }
}

public sealed class RenderCliCommand : CliCommand
{
    private const string UsageText = "render <docId> <pageNum|all> [-o dir] [--format png|jpg] [--dpi 72..600] [--quality 1..100|low|medium|high|max] [--overlay]";

    public RenderCliCommand()
        : base(new CommandDescriptor(
            Verb: "render",
            Usage: UsageText,
            Description: "Renders full PDF pages with optional bounding-box, caption, and mask inspection overlays.",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg render Doc_2026... 1 -o ./preview --overlay --dpi 150",
                "melomg render Doc_2026... all -o ./pages --format jpg --quality high"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "format", "dpi", "quality", "overlay"
            }))
    {
    }

    public sealed class Handler(RenderPagesHandler useCase) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            var pos = context.PositionalArgs;
            if (pos.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            string docId = pos[0];
            if (!CliCommandHelpers.TryGetIntOption(context, "dpi", out var dpiOpt, out int dpiErr))
                return dpiErr;

            string format = context.NamedOptions.TryGetValue("format", out var fmt) && !string.IsNullOrWhiteSpace(fmt)
                ? fmt
                : "png";
            context.NamedOptions.TryGetValue("quality", out var qualityOpt);
            bool overlay = context.NamedOptions.ContainsKey("overlay");

            bool renderAll = string.Equals(pos[1], "all", StringComparison.OrdinalIgnoreCase);
            int? pageNum = null;
            if (!renderAll)
            {
                if (!int.TryParse(pos[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPage))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidNumber", $"Page target '{pos[1]}' must be a 1-based page number or 'all'.", context.GlobalOptions.Json);
                pageNum = parsedPage;
            }

            var res = await useCase.HandleAsync(
                new RenderPagesCommand(docId, pageNum, renderAll, context.GlobalOptions.OutputDirectory, format, dpiOpt, overlay, qualityOpt),
                context.CancellationToken);

            return CliCommandHelpers.Finish(context, res, v =>
            {
                var sb = new StringBuilder();
                string ovTag = v.Overlay ? ", overlay=ON" : "";
                sb.AppendLine($"Rendered {v.RenderedCount} page(s) ({v.Format.ToUpperInvariant()} @ {v.Dpi} DPI, q={v.Quality}{ovTag}) -> '{v.OutputDirectory}':");
                foreach (var art in v.Artifacts)
                    sb.AppendLine($"  page {art.PageNumber}: {art.PixelWidth}x{art.PixelHeight}px -> {art.OutputImagePath}");
                return sb.ToString().TrimEnd();
            });
        }
    }
}
