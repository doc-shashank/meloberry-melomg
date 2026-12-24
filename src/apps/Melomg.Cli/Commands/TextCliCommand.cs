using Melomg.Application.Configuration;
using Melomg.Application.Orchestration;
using Melomg.Cli.Abstractions;

namespace Melomg.Cli.Commands;

public sealed class TextCliCommand : CliCommand
{
    private const string UsageText = "text <pdfPath|docId|docId#pN> [--pages <range|all>] [--heading <query>] [--level <1..4>] [--no-tables] [--format markdown|json] [--include-captions] [--include-headers] [--no-dehyphenate] [--refresh] [-o <file>]";

    public TextCliCommand()
        : base(new CommandDescriptor(
            Verb: "text",
            Usage: UsageText,
            Description: "Extracts structured headings (H1-H4), paragraphs, list items, and Markdown tables in reading order (supports page-wise and heading-wise targeting).",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg text ./chapter1.pdf --pages 1-5",
                "melomg text Doc_2026... --heading \"Mitosis\" --level 2",
                "melomg text Doc_2026... --format json --json",
                "melomg text Doc_2026...#p3 -o ./page3.md"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "pages", "heading", "level", "no-tables", "format", "include-captions", "include-headers", "no-dehyphenate", "refresh"
            }))
    {
    }

    public sealed class Handler(
        ExtractTextHandler useCase,
        IDefaultSettingsRepository defaultsRepository) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryGetIntOption(context, "level", out var headingLevel, out int lvlErr))
                return lvlErr;

            var savedDefaults = await defaultsRepository.GetDefaultsAsync(context.CancellationToken);
            context.NamedOptions.TryGetValue("pages", out var pages);
            context.NamedOptions.TryGetValue("heading", out var headingQuery);
            string format = context.NamedOptions.TryGetValue("format", out var fmt) && !string.IsNullOrWhiteSpace(fmt)
                ? fmt
                : (context.GlobalOptions.Json ? "json" : savedDefaults.TextFormat);
            bool includeCaptions = context.NamedOptions.ContainsKey("include-captions");
            bool excludeHeadersFooters = !context.NamedOptions.ContainsKey("include-headers") && savedDefaults.ExcludeHeadersFooters;
            bool deHyphenate = !context.NamedOptions.ContainsKey("no-dehyphenate") && savedDefaults.DeHyphenate;
            bool includeTables = !context.NamedOptions.ContainsKey("no-tables");
            bool refresh = context.NamedOptions.ContainsKey("refresh");

            var res = await useCase.HandleAsync(
                new ExtractTextCommand(
                    context.PositionalArgs[0],
                    pages,
                    format,
                    includeCaptions,
                    excludeHeadersFooters,
                    deHyphenate,
                    NormalizeLigatures: savedDefaults.NormalizeLigatures,
                    RefreshCache: refresh,
                    OutputPath: context.GlobalOptions.OutputDirectory,
                    HeadingQuery: headingQuery,
                    HeadingLevel: headingLevel,
                    IncludeTables: includeTables),
                context.CancellationToken);

            return CliCommandHelpers.Finish(context, res, v =>
            {
                if (!string.IsNullOrWhiteSpace(v.OutputFilePath))
                    return $"Extracted {v.BlockCount} block(s) ({v.HeadingCount} heading(s), {v.ParagraphCount} paragraph(s){(v.FromCache ? ", cached" : "")}) -> '{v.OutputFilePath}'.";
                return v.Markdown ?? $"Extracted {v.BlockCount} block(s) ({v.HeadingCount} heading(s), {v.ParagraphCount} paragraph(s){(v.FromCache ? ", cached" : "")}).";
            });
        }
    }
}
