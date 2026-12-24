using System.Runtime.InteropServices;
using System.Text;
using Melomg.Cli.Abstractions;
using Melomg.Domain.Kernel;

namespace Melomg.Cli.Commands;

public sealed class PrimeCliCommand : CliCommand
{
    public const string GrammarCard =
        """
        melomg — Agent-first PDF region, table, text & bundle extractor (figures, diagrams, charts, tables, formulas, boxes, algorithms, sub-panels, SVGs).
        Env: MELOMG_AGENT=1 => --json (minified). MELOMG_APP_DATA=<dir> | --app-data <dir> | -o <dir> | --

        ADDR: <docId> | <docId>#<num> (e.g. #2.1) | <docId>#f<idx> | <docId>#p<page> | <docId>#n:<num> | <figId>

        CMDS:
          prime [--format grammar|agents-md]    This grammar card or compact AGENTS.md reference
          spec [topic...]                       Micro-docs: extract bundle patch mask batch vocab onnx errors
          ingest <pdf|dir|docId> [-o dir] [opts] Ingest PDF -> returns vocab + outline + anomalies (--project, --refresh, --retain-db, --offline, --quiet, --verbose)
          get <addr> [--view outline|full|ids]  Inspect doc or item (--page, --category, --min-conf)
          ls [dir]                              List workspaces
          extract <addr|pdf> [nums|all...] [-o dir] [opts] Extract figure(s)/table(s)/formula(s)/box(es) (--table-format image|markdown|both, --coords, --tight-label-masks, --mask-padding n, --split-panels, --preserve-vectors, --quality, --dpi, --manifest, --include-caption, --mask-all, --mask-match <pat>, --detect-labels, --tight-bounds, --contour, --quiet)
          text <pdf|docId|docId#pN> [opts]      Extract headings (H1-H4), paragraphs & Markdown tables (--pages, --heading <query>, --level 1..4, --no-tables, --format markdown|json)
          bundle <pdf|docId|docId#pN> [-o dir]  Combined text + image + table bundle with heading/page folder routing (--split heading|page|none, --split-level 1..4, --folder-threshold 1..4, --asset-layout assigned|bulk, --table-format image|markdown|both, --coords, --split-panels, --preserve-vectors)
          patch <addr> [file|-] [--set k=v]... [--move idx:shift|exchange] Update title or item bbox/caption/label/num/category/order
          add <docId> <p> <x> <y> <w> <h>       Register manual region (--category figure|diagram|chart|table|formula|box|algorithm|region, --num, --label, --caption)
          mask <figAddr> <ls|add|auto|rm|clear> Manage rectangular or --polygon label redaction masks
          render <docId> <p|all> [-o dir] [--overlay] Render full page(s) for QA
          rm <addr>                             Delete workspace or figure immediately
          check <addr> [--quiet] [--verbose]    Verify PDF SHA-256, bounds, image headers, and sequence anomalies
          batch <file|->                        Run JSON op array ($0.id / $prev.id, e.g. "$0.id#2.1")
          model <info|set|threshold|reset>      Configure ONNX model (--role layout|segmentation|text-det)
          runtime <status|install|uninstall>    Manage AppData ONNX Runtime
          cache <status|clear>                  Inspect or clear AppData document cache
          config <ui|get|set|reset>             Launch localhost Control Panel UI or manage persisted defaults
          version                               CLI version & capabilities

        Default workspace: %LOCALAPPDATA%/Meloberry/melomg/cache/docs/Doc_* (unless -o or --project).
        EXIT: 0=OK 1=IO/General 2=Validation/Lint 3=NotFound 4=Conflict
        """;

    public PrimeCliCommand()
        : base(new CommandDescriptor(
            Verb: "prime",
            Usage: "prime [--format grammar|agents-md]",
            Description: "Prints the compact AI-agent grammar card or embeddable AGENTS.md reference.",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg prime",
                "melomg prime --format agents-md --json"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "format" }))
    {
    }

    public static string BuildAgentsMdGuide()
    {
        return
            """
            ## `melomg` PDF Extraction & Label Masking Reference
            - Multi-category extractor (`figure|diagram|chart|table|formula|box|algorithm|region`; `--json` or `MELOMG_AGENT=1`; exits `0` OK, `2` validation, `3` not found, `4` conflict).
            - Extract (auto-reuses retained `Doc_*` store): `melomg extract <pdf> "Fig. 2.1" -o ./assets --quality high --coords --table-format both --retain-db`
            - Bundle (heading/page split + folder routing): `melomg bundle <pdf> -o ./out --split heading --split-level 2 --asset-layout assigned`
            - Text (H1-H4 + Markdown tables): `melomg text <pdf|docId> --pages 1-5 --heading "Mitosis" --level 2`
            - Masking & extras: `--coords` (`.coords.json`), `--tight-label-masks`, `--mask-all`, `melomg mask <docId>#<num> <ls|add|auto|rm|clear>`, `--split-panels`, `--preserve-vectors`.
            """.Replace("\r\n", "\n");
    }

    public sealed class Handler : ICommandHandler
    {
        public Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count > 0)
                return Task.FromResult(CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: prime [--format grammar|agents-md]", context.GlobalOptions.Json));

            string format = context.NamedOptions.TryGetValue("format", out var rawFmt) && !string.IsNullOrWhiteSpace(rawFmt)
                ? rawFmt.Trim().ToLowerInvariant()
                : "grammar";

            if (format is not ("grammar" or "agents-md"))
            {
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unsupported prime format '{rawFmt}'. Use 'grammar' or 'agents-md'.",
                    context.GlobalOptions.Json));
            }

            if (format == "agents-md")
            {
                string guide = BuildAgentsMdGuide();
                int approxTokens = Math.Max(1, (int)Math.Ceiling(guide.Length / 4.0));
                var agentsPayload = new PrimeAgentsMdPayload(guide, approxTokens);
                CliCommandHelpers.WriteOutput(context, agentsPayload, guide);
                return Task.FromResult(ExitCodes.Success);
            }

            string version = VersionCliCommand.GetCliVersion();
            var payload = new PrimePayload("melomg", version, GrammarCard.TrimEnd());
            CliCommandHelpers.WriteOutput(context, payload, GrammarCard.TrimEnd());
            return Task.FromResult(ExitCodes.Success);
        }
    }
}

public sealed class SpecCliCommand : CliCommand
{
    private static readonly (string Topic, string Summary, string Content)[] Topics =
    [
        ("extract", "Crop-only extraction flags, number targeting, quality presets, and one-shot PDF mode",
            """
            # extract
            Syntax: melomg extract <addr|pdfPath> [nums|all...] [-o dir] [opts]
            Crop-only: renders PDF page region via PDFium and crops to PNG/JPG (never dumps embedded /Image streams).
            Targeting:
              melomg extract Doc_...#2.1 -o ./assets --quality high
              melomg extract Doc_... 2.1 2.4 -o ./assets
              melomg extract Doc_... "Fig. 2.1" "Diagram 2.4" -o ./assets
              melomg extract Doc_... 2.1,2.4 -o ./assets
              melomg extract ./paper.pdf 2.1 -o ./assets   (one-shot ephemeral ingest -> crop -> auto-cleanup)
              melomg extract ./paper.pdf "Figure 2.1" -o ./assets --retain-db   (reuses matching Doc_* store by SHA-256 or canonical path + size/mtime)
            Options:
              --format png|jpg          (default png)
              --quality low|medium|high|max|1..100  (presets set default DPI: low=96, medium=150, high=240, max=300)
              --dpi 72..600             (overrides preset DPI)
              --padding 0..100          (default 8 px)
              --include-caption         (include matched caption in crop)
              --mask-all                (redact all detected text labels inside figure)
              --mask-match <patterns>   (comma-separated literal/glob/regex patterns, 250ms timeout)
              --mask-style solid|blur|pixelate|whiteout
              --mask-color <#RRGGBB>
              --mask-padding 0..20      (pixel margin around masks; default 1)
              --tight-label-masks       (opt-in pixel ink snapping for label masks; off by default)
              --no-masks                (ignore saved masks)
              --detect-labels           (emit normalized label boxes in JSON/.meta.json without modifying PNG pixels)
              --coords                  (emit standalone lightweight <stem>.coords.json element coordinate array)
              --table-format image|markdown|both (for Table items: crop image, GFM .md table, or both)
              --split-panels            (detect and extract sub-panels like (a), (b) as separate crops)
              --preserve-vectors        (export raw vector/chemical-scheme paths alongside crops as <stem>.svg)
              --tight-bounds            (trim excess whitespace to exact foreground pixel boundaries)
              --contour                 (extract exact outer silhouette contour polygon in JSON/.meta.json)
              --meta                    (emit .meta.json sidecar per image)
              --manifest                (emit <outDir>/manifest.json mapping num -> path, page, caption)
              --keep-overlay            (do not delete tracked QA overlays)
              --retain-db               (keep %LOCALAPPDATA%/Meloberry/melomg/cache/docs/Doc_*.db after extraction)
              --offline                 (skip runtime auto-install)
              --quiet | --verbose       (omit or expand artifact details)
            """),
        ("bundle", "Combined heading/page-wise text, image, and table bundling with folder routing",
            """
            # bundle
            Syntax: melomg bundle <pdfPath|docId|docId#pN> [-o dir] [opts]
            Splits text into singular files for higher-level headings (< --folder-threshold) and flat folders
            (no nesting, with '> **Part of:** ...' parent breadcrumbs) for lower-level headings (>= --folder-threshold) or pages.
            Options:
              --split heading|page|none          (default heading)
              --split-level 1..4                 (default 2)
              --folder-threshold 1..4            (default 2: L1 -> single .md file, L2..L4 -> flat folders)
              --heading <query>                  (filter to matching section/parent heading)
              --pages <range|all>                (restrict pages)
              --no-images                        (text-only bundle)
              --asset-layout assigned|bulk       (assigned places images in matching section folder; bulk groups into assets/)
              --table-format image|markdown|both (default both)
              --coords | --tight-label-masks | --split-panels | --preserve-vectors | --meta | --retain-db | --offline
            """),
        ("patch", "Surgical partial updates via --set, --move, or JSON/stdin",
            """
            # patch
            Syntax: melomg patch <addr> [file|-] [--set k=v]... [--move idx:shift|exchange]
            Doc fields (<docId>): title
            Figure fields (<docId>#<num|fN> | <figId>):
              bbox=x,y,w,h  caption="text"  label="text"  num="2.1"  category=figure|diagram|chart
            JSON schema (file or stdin '-'):
              { "title"?: string }  (on Doc_*)
              { "bbox"?: [x,y,w,h], "caption"?: string, "label"?: string, "num"?: string, "category"?: "figure"|"diagram"|"chart", "move"?: "1:shift" }
            """),
        ("mask", "Label redaction masks on a figure",
            """
            # mask
            Syntax: melomg mask <figAddr> <ls|add|auto|rm|clear> [args...]
            Subcommands:
              ls                                      List saved masks + detected text labels
              add <x> <y> <w> <h> [--label t] [--style solid|blur|pixelate|whiteout] [--color #RRGGBB]
              add --polygon "x1,y1;x2,y2;x3,y3;..." [--label t] [--style ...] [--color ...]
              auto [--match <p1,p2>] [--style ...] [--color ...]
              rm <maskIndex>
              clear
            """),
        ("batch", "Atomic-style sequential JSON batch execution with $0.id / $prev.id",
            """
            # batch
            Syntax: melomg batch <file|->
            Input: JSON array of op objects. Interpolates $0.id / $prev.id in 'addr' (e.g. "$0.id#2.1").
            Supported ops:
              { "op": "ingest", "pdf": "./p.pdf", "out"?: "./w", "project"?: false, "refresh"?: false, "retainDb"?: true, "offline"?: true, "confidence"?: 0.4, "title"?: "...", "quiet"?: false, "verbose"?: false }
              { "op": "get", "addr": "$0.id", "view"?: "outline"|"full"|"ids" }
              { "op": "extract", "addr": "$0.id", "selectors": ["2.1","2.4"], "out"?: "./assets", "format"?: "png", "quality"?: "high", "dpi"?: 240, "naming"?: "number", "manifest"?: true, "quiet"?: false }
              { "op": "patch", "addr": "$0.id#2.1", "set": { "caption"?: "...", "label"?: "...", "num"?: "...", "category"?: "diagram", "bbox"?: [x,y,w,h], "move"?: "1:shift", "title"?: "..." } }
              { "op": "add", "addr": "$0.id", "page": 1, "bbox": [x,y,w,h], "category"?: "diagram", "num"?: "2.5", "caption"?: "...", "label"?: "..." }
              { "op": "mask", "addr": "$0.id#2.1", "action": "ls"|"add"|"auto"|"rm"|"clear", "bbox"?: [x,y,w,h], "label"?: "...", "match"?: "...", "style"?: "blur", "color"?: "#RRGGBB", "index"?: 1 }
              { "op": "render", "addr": "$0.id", "page"?: 1, "all"?: false, "out"?: "./qa", "quality"?: "high"|85, "overlay"?: true }
              { "op": "check", "addr": "$0.id", "quiet"?: false, "verbose"?: false }
              { "op": "rm", "addr": "$0.id" }
            """),
        ("vocab", "Automatic PDF vocabulary detection and number-only targeting",
            """
            # vocab
            melomg scans PDF captions across figures, diagrams, charts, tables, boxes, formulas, and algorithms,
            while rejecting inline prose references ("Figure 2.1 shows...").
            Detected 'vocab' + anomaly lint returned on 'ingest' & 'check':
              { "primary": "Fig.", "prefixes": ["Fig."], "style": "hierarchical", "numbered": 6, "unnumbered": 0 }
              anomalies?: [Anomaly.SequenceGap, Anomaly.DuplicateNumber, Anomaly.OutOfOrderNumber, Anomaly.UnnumberedFigure, Anomaly.LowConfidence], suspectPages?: [5, 6]
            Targeting:
              Caller only supplies the number: #2.1 or 'extract <docId> 2.1 2.4' or 'extract ./paper.pdf "Table 2.1"'.
              Sub-panels: #2.1 expands to 2.1a, 2.1b on 'extract' if parent 2.1 does not exist; use #2.1a or #f<idx> for single-target edits.
              Escape #f<n> / #p<n> collisions with #n:<num> (e.g. #n:p2).
            """),
        ("onnx", "ONNX Runtime, open multi-category layout decoding, and Tier-2 auxiliary slots",
            """
            # onnx
            Open FigureCategory enum: figure, diagram, chart, table, formula, box, algorithm, region (no allowlist drops).
            DocLayout-YOLO and PDF heuristics detect figures, diagrams, charts, tables, formulas, callout boxes, algorithms, and compact vector/chemical schemes.
            Commands:
              melomg runtime status | install [--provider directml|cpu] [--skip-model] [--force] | uninstall [--keep-model]
              melomg model info | set <onnxPath> [--confidence 0.05..0.99] [--iou 0.10..0.95] | threshold <conf> [iou] | reset
            """),
        ("errors", "JSON envelope and exit codes",
            """
            # errors
            Success (exit 0, stdout): {"success":true,"data":{...}}
            Failure (exit != 0, stderr): {"success":false,"error":{"code":"...","description":"...","type":"...","path":"...","hint":"...","details":{...}}}
            Failed 'check --json' exits 2 with Lint.Failed + full LintReportResponse in error.details (lowercase severity: "warning"|"error") on stderr and empty stdout.
            Codes: 0=Success 1=IO/General 2=Validation/Json/Lint 3=NotFound 4=Conflict(AmbiguousNumber/ProjectExists)
            """)
    ];

    public SpecCliCommand()
        : base(new CommandDescriptor(
            Verb: "spec",
            Usage: "spec [topic...]",
            Description: "Prints focused micro-schemas and documentation for extract, patch, mask, batch, vocab, onnx, or errors.",
            HandlerType: typeof(Handler),
            Examples: ["melomg spec", "melomg spec extract vocab"],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
    {
    }

    public sealed class Handler : ICommandHandler
    {
        public Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count == 0)
            {
                var topicItems = Topics.Select(t => new SpecTopicItem(t.Topic, t.Summary)).ToList();
                var sb = new StringBuilder();
                foreach (var t in Topics)
                    sb.AppendLine($"  {t.Topic,-10} {t.Summary}");
                CliCommandHelpers.WriteOutput(context, new SpecResponse(Topics: topicItems), sb.ToString().TrimEnd());
                return Task.FromResult(ExitCodes.Success);
            }

            var matched = new List<SpecEntryPayload>();
            foreach (var raw in context.PositionalArgs)
            {
                var found = Topics.FirstOrDefault(t => string.Equals(t.Topic, raw.Trim(), StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(found.Topic))
                {
                    return Task.FromResult(CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Spec.NotFound",
                        $"Unknown spec topic '{raw}'.",
                        context.GlobalOptions.Json,
                        hint: $"Available topics: {string.Join(", ", Topics.Select(t => t.Topic))}."));
                }
                if (matched.All(m => !string.Equals(m.Topic, found.Topic, StringComparison.OrdinalIgnoreCase)))
                    matched.Add(new SpecEntryPayload(found.Topic, found.Content.TrimEnd()));
            }

            string text = string.Join(Environment.NewLine + Environment.NewLine, matched.Select(m => m.Content));
            CliCommandHelpers.WriteOutput(context, new SpecResponse(Specs: matched), text);
            return Task.FromResult(ExitCodes.Success);
        }
    }
}

public sealed class VersionCliCommand : CliCommand
{
    public VersionCliCommand()
        : base(new CommandDescriptor(
            Verb: "version",
            Usage: "version",
            Description: "Prints melomg CLI version and .NET runtime details.",
            HandlerType: typeof(Handler),
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
    {
    }

    public static string GetCliVersion() =>
        MelomgVersion.Resolve(typeof(VersionCliCommand).Assembly);

    public sealed class Handler : ICommandHandler
    {
        public Task<int> InvokeAsync(CliInvocationContext context)
        {
            string ver = GetCliVersion();
            var payload = new VersionPayload(
                "melomg",
                ver,
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription,
                MelomgVersion.Capabilities);
            CliCommandHelpers.WriteOutput(context, payload, $"melomg {ver} ({RuntimeInformation.FrameworkDescription})");
            return Task.FromResult(ExitCodes.Success);
        }
    }
}
