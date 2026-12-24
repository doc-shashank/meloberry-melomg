using System.Text;
using Melomg.Application.Orchestration;
using Melomg.Cli.Abstractions;
using Melomg.Domain.Documents;

namespace Melomg.Cli.Commands;

public sealed class CheckCliCommand : CliCommand
{
    private const string UsageText = "check <addr> [--quiet] [--verbose]";

    public CheckCliCommand()
        : base(new CommandDescriptor(
            Verb: "check",
            Usage: UsageText,
            Description: "Verifies stored PDF SHA-256 integrity, figure bounds, extracted image headers, and sequence anomalies.",
            HandlerType: typeof(Handler),
            Examples: ["melomg check Doc_2026...", "melomg check Doc_2026...#2.1 --json"],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "quiet", "verbose" }))
    {
    }

    public sealed class Handler(LintDocumentHandler useCase) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            bool quiet = context.NamedOptions.ContainsKey("quiet");
            bool verbose = context.NamedOptions.ContainsKey("verbose");
            var res = await useCase.HandleAsync(new LintDocumentQuery(context.PositionalArgs[0], quiet, verbose), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var report = res.Value;
            var sb = new StringBuilder();
            sb.AppendLine($"Check {report.TargetId}: {(report.IsClean ? "CLEAN" : "FAILED")} ({report.ErrorCount} error(s), {report.WarningCount} warning(s))");
            if (verbose && report.CheckedFigureCount.HasValue && report.SourcePdfVerified.HasValue)
                sb.AppendLine($"Checked {report.CheckedFigureCount.Value} figure(s); source PDF verified: {(report.SourcePdfVerified.Value ? "yes" : "no")}");
            foreach (var issue in report.Issues)
                sb.AppendLine($"  [{issue.Severity}] {issue.Code} ({issue.EntityId}): {issue.Message}");
            if (report.SuspectPages is { Count: > 0 })
                sb.AppendLine($"Suspect pages for QA: {string.Join(", ", report.SuspectPages)}");

            var formatted = sb.ToString().TrimEnd();
            if (!report.IsClean)
            {
                if (context.GlobalOptions.Json)
                {
                    var lintErr = LintErrors.Failed(report.ErrorCount);
                    var payload = System.Text.Json.JsonSerializer.Serialize(
                        new CliJsonErrorEnvelope(false, new CliJsonErrorBody(
                            lintErr.Code, lintErr.Description, lintErr.Type.ToString(), Details: report)),
                        MelomgCliJsonContext.Default.CliJsonErrorEnvelope);
                    context.Console.Error.WriteLine(payload);
                }
                else
                {
                    context.Console.Error.WriteLine(formatted);
                }
                return ExitCodes.ValidationError;
            }

            CliCommandHelpers.WriteOutput(context, report, formatted);
            return ExitCodes.Success;
        }
    }
}
