using Melomg.Application.Abstractions;
using Melomg.Application.UseCases.Diagnostics;
using Melomg.Cli.Abstractions;

namespace Melomg.Cli.Commands;

public sealed class CacheCliCommand : CliCommand
{
    private const string UsageText = "cache <status|clear> [--include-projects]";

    public CacheCliCommand()
        : base(new CommandDescriptor(
            Verb: "cache",
            Usage: UsageText,
            Description: "Inspects or clears AppData document caches and orphan temporary directories.",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg cache status",
                "melomg cache status --json",
                "melomg cache clear",
                "melomg cache clear --json"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "include-projects" }))
    {
    }

    public sealed class Handler(
        GetCacheStatusHandler getStatus,
        ClearCacheHandler clearCache) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            string sub = context.PositionalArgs[0].ToLowerInvariant();
            switch (sub)
            {
                case "status":
                {
                    var res = await getStatus.HandleAsync(new GetCacheStatusQuery(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    var s = res.Value;
                    string text =
                        $"Cache Directory: {s.CacheDirectory}\n" +
                        $"Cached Docs:     {s.CachedDocumentCount}\n" +
                        $"Orphan Temps:    {s.OrphanTempCount}\n" +
                        $"Stale Registry:  {s.StaleRegistryCount}\n" +
                        $"Total Size:      {s.TotalBytes / 1024.0 / 1024.0:F2} MB ({s.TotalBytes} bytes)";
                    CliCommandHelpers.WriteOutput(context, s, text);
                    return ExitCodes.Success;
                }
                case "clear":
                {
                    bool includeProjects = context.NamedOptions.ContainsKey("include-projects");
                    var res = await clearCache.HandleAsync(new ClearCacheCommand(includeProjects), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    var r = res.Value;
                    string text =
                        $"Cleared {r.RemovedDocuments} cached document(s), {r.RemovedTempDirs} temp folder(s), " +
                        $"pruned {r.PrunedRegistryEntries} stale registry entry(ies), freed {r.FreedBytes / 1024.0 / 1024.0:F2} MB.";
                    CliCommandHelpers.WriteOutput(context, r, text);
                    return ExitCodes.Success;
                }
                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown cache subcommand '{sub}'. Use status or clear.",
                        context.GlobalOptions.Json);
            }
        }
    }
}
