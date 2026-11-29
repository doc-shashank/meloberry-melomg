using System.Text;
using System.Text.Json;
using Melomg.Cli.Abstractions;
using Melomg.Domain.Common;

namespace Melomg.Cli.Commands;

public sealed class BatchCliCommand : CliCommand
{
    private const string UsageText = "batch <file|->";

    public BatchCliCommand()
        : base(new CommandDescriptor(
            Verb: "batch",
            Usage: UsageText,
            Description: "Executes a JSON array of operations sequentially with $0.id / $prev.id reference interpolation.",
            HandlerType: typeof(Handler),
            Examples: ["melomg batch ops.json --json", "melomg batch - --json < ops.json"],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
    {
    }

    public sealed class Handler(BatchStepExecutor stepExecutor) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            var readRes = await CliCommandHelpers.ReadFileOrStdinAsync(context.PositionalArgs[0], context.Console, context.CancellationToken);
            if (!readRes.IsSuccess) return readRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(readRes.Value);
            }
            catch (JsonException ex)
            {
                return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", ex.Message, context.GlobalOptions.Json);
            }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", "Batch input must be a JSON array.", context.GlobalOptions.Json);

                var stepIds = new List<string?>();
                string? prevId = null;
                var results = new List<BatchOpResultItem>();
                int i = 0;

                foreach (var elem in doc.RootElement.EnumerateArray())
                {
                    string stepPath = $"batch[{i}]";
                    if (elem.ValueKind != JsonValueKind.Object)
                        return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", "Each batch entry must be an object.", context.GlobalOptions.Json, path: stepPath);

                    var opRes = BatchJsonReader.ReadOptionalString(elem, "op", stepPath);
                    if (!opRes.IsSuccess)
                        return Result.Failure(opRes.Error!).ToExitCode(context.Console, context.GlobalOptions.Json);
                    if (string.IsNullOrWhiteSpace(opRes.Value))
                        return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", "Missing required 'op' string.", context.GlobalOptions.Json, path: $"{stepPath}.op");

                    string op = opRes.Value.Trim().ToLowerInvariant();
                    var stepRes = await stepExecutor.ExecuteStepAsync(elem, op, stepPath, stepIds, prevId, context);
                    if (!stepRes.IsSuccess)
                    {
                        var err = stepRes.Error! with { Path = stepRes.Error.Path ?? stepPath };
                        return Result.Failure(err).ToExitCode(context.Console, context.GlobalOptions.Json);
                    }

                    string? createdOrTargetId = stepRes.Value;
                    stepIds.Add(createdOrTargetId);
                    if (!string.IsNullOrWhiteSpace(createdOrTargetId))
                        prevId = createdOrTargetId;

                    results.Add(new BatchOpResultItem(i, op, createdOrTargetId, true));
                    i++;
                }

                var response = new BatchResponse(results.Count, results);
                var sb = new StringBuilder();
                sb.AppendLine($"Batch completed {response.ExecutedCount} operation(s):");
                foreach (var r in response.Results)
                    sb.AppendLine($"  [{r.Index}] {r.Op} -> {r.Id ?? "ok"}");

                CliCommandHelpers.WriteOutput(context, response, sb.ToString().TrimEnd());
                return ExitCodes.Success;
            }
        }
    }
}
