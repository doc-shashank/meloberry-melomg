using System.Globalization;
using System.Text;
using Melomg.Application.Documents;
using Melomg.Application.Orchestration;
using Melomg.Cli.Abstractions;

namespace Melomg.Cli.Commands;

public sealed class MaskCliCommand : CliCommand
{
    private const string UsageText = "mask <figAddr> <ls|add|auto|rm|clear> [args...]";

    public MaskCliCommand()
        : base(new CommandDescriptor(
            Verb: "mask",
            Usage: UsageText,
            Description: "Lists, adds, auto-detects, removes, or clears label obfuscation masks on a figure.",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg mask Doc_2026...#2.1 ls",
                "melomg mask Doc_2026...#2.1 auto --match \"Neutrophil,Macrophage\" --style solid",
                "melomg mask Fig_2026... add 120 240 85 18 --label \"Label\" --style blur",
                "melomg mask Doc_2026...#2.1 rm 1",
                "melomg mask Doc_2026...#2.1 clear"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "label", "style", "color", "match", "polygon"
            }))
    {
    }

    public sealed class Handler(
        ListFigureMasksHandler listHandler,
        AddFigureMaskHandler addHandler,
        AutoMaskFigureLabelsHandler autoHandler,
        RemoveFigureMaskHandler removeHandler,
        ClearFigureMasksHandler clearHandler) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            var pos = context.PositionalArgs;
            if (pos.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            string figAddr = pos[0];
            string sub = pos[1].ToLowerInvariant();
            switch (sub)
            {
                case "ls":
                    if (pos.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mask <figAddr> ls", context.GlobalOptions.Json);
                    return CliCommandHelpers.Finish(context, await listHandler.HandleAsync(new ListFigureMasksQuery(figAddr), context.CancellationToken), v =>
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine($"Masks on {v.FigureId} (p{v.PageNumber}): {v.SavedMasks.Count} saved, {v.DetectedLabels.Count} detected label(s)");
                        foreach (var m in v.SavedMasks)
                            sb.AppendLine($"  [M{m.Index}] ({m.BoundingBoxPts.X:F1},{m.BoundingBoxPts.Y:F1},{m.BoundingBoxPts.Width:F1},{m.BoundingBoxPts.Height:F1}) {m.Style} {m.LabelText}".TrimEnd());
                        foreach (var l in v.DetectedLabels)
                            sb.AppendLine($"  [L{l.Index}] \"{l.Text}\" @ ({l.BoundingBoxPts.X:F1},{l.BoundingBoxPts.Y:F1},{l.BoundingBoxPts.Width:F1},{l.BoundingBoxPts.Height:F1})");
                        return sb.ToString().TrimEnd();
                    });
                case "add":
                {
                    context.NamedOptions.TryGetValue("label", out var labelText);
                    context.NamedOptions.TryGetValue("style", out var style);
                    context.NamedOptions.TryGetValue("color", out var color);

                    if (context.NamedOptions.TryGetValue("polygon", out var rawPoly) && !string.IsNullOrWhiteSpace(rawPoly))
                    {
                        if (pos.Count != 2)
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mask <figAddr> add --polygon \"x1,y1;x2,y2;x3,y3;...\" [--label text] [--style solid|blur|pixelate|whiteout] [--color #RRGGBB]", context.GlobalOptions.Json);

                        var polyRes = Melomg.Domain.Documents.PolygonRegion.TryParse(rawPoly);
                        if (!polyRes.IsSuccess)
                            return polyRes.ToExitCode(context.Console, context.GlobalOptions.Json);

                        var bb = polyRes.Value.ComputeBoundingBox();
                        return CliCommandHelpers.Finish(
                            context,
                            await addHandler.HandleAsync(new AddFigureMaskCommand(figAddr, bb.X, bb.Y, bb.Width, bb.Height, labelText, style, color, polyRes.Value.Points), context.CancellationToken),
                            v => $"Added polygon mask #{v.AddedMask.Index} ({v.AddedMask.Style}) to {v.FigureId}.");
                    }

                    Span<double> coords = stackalloc double[4];
                    if (pos.Count != 6 || !CliCommandHelpers.TryParseDoubles(pos, 2, coords))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mask <figAddr> add <x> <y> <w> <h> [--label text] [--style solid|blur|pixelate|whiteout] [--color #RRGGBB]", context.GlobalOptions.Json);

                    return CliCommandHelpers.Finish(
                        context,
                        await addHandler.HandleAsync(new AddFigureMaskCommand(figAddr, coords[0], coords[1], coords[2], coords[3], labelText, style, color), context.CancellationToken),
                        v => $"Added mask #{v.AddedMask.Index} ({v.AddedMask.Style}) to {v.FigureId}.");
                }
                case "auto":
                    if (pos.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mask <figAddr> auto [--match p1,p2] [--style ...] [--color ...]", context.GlobalOptions.Json);
                    context.NamedOptions.TryGetValue("match", out var match);
                    context.NamedOptions.TryGetValue("style", out var autoStyle);
                    context.NamedOptions.TryGetValue("color", out var autoColor);
                    return CliCommandHelpers.Finish(
                        context,
                        await autoHandler.HandleAsync(new AutoMaskFigureLabelsCommand(figAddr, match, autoStyle, autoColor), context.CancellationToken),
                        v => $"Auto-masked {v.AddedCount} label(s) on {v.FigureId} (total: {v.TotalMasks}).");
                case "rm":
                    if (pos.Count != 3 || !int.TryParse(pos[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int maskIndex))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mask <figAddr> rm <maskIndex>", context.GlobalOptions.Json);
                    return CliCommandHelpers.Finish(
                        context,
                        await removeHandler.HandleAsync(new RemoveFigureMaskCommand(figAddr, maskIndex), context.CancellationToken),
                        v => $"Removed mask #{v.RemovedMaskIndex} from {v.FigureId} (remaining: {v.RemainingMasks}).");
                case "clear":
                    if (pos.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mask <figAddr> clear", context.GlobalOptions.Json);
                    return CliCommandHelpers.Finish(
                        context,
                        await clearHandler.HandleAsync(new ClearFigureMasksCommand(figAddr), context.CancellationToken),
                        v => $"Cleared {v.ClearedCount} mask(s) from {v.FigureId}.");
                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown mask subcommand '{sub}'. Use ls, add, auto, rm, or clear.", context.GlobalOptions.Json);
            }
        }
    }
}
