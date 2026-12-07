using System.Globalization;
using System.Text;
using Melomg.Application.Abstractions;
using Melomg.Application.UseCases.Models;
using Melomg.Cli.Abstractions;

namespace Melomg.Cli.Commands;

public sealed class ModelCliCommand : CliCommand
{
    private const string UsageText = "model <info|set|threshold|reset> [args...]";

    public ModelCliCommand()
        : base(new CommandDescriptor(
            Verb: "model",
            Usage: UsageText,
            Description: "Inspects, sets, tunes thresholds, or resets the ONNX layout detection model.",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg model info",
                "melomg model set ./doclaynet.onnx --confidence 0.40 --iou 0.45",
                "melomg model threshold 0.35 0.50",
                "melomg model reset"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "confidence", "iou", "role" }))
    {
    }

    public sealed class Handler(
        GetModelInfoHandler getInfo,
        SetModelHandler setModel,
        SetModelThresholdHandler setThreshold,
        ResetModelHandler resetModel) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count == 0)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            string sub = context.PositionalArgs[0].ToLowerInvariant();
            switch (sub)
            {
                case "info":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

                    var res = await getInfo.HandleAsync(new GetModelInfoQuery(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    var m = res.Value;
                    var text =
                        $"ONNX Model:  {m.ModelName} ({(m.IsBuiltIn ? "built-in" : "custom")})\n" +
                        $"Path:        {m.ModelPath}\n" +
                        $"Format:      IR v{m.IrVersion}, Opset {m.OpsetVersion}, Input=[1, 3, {m.InputHeight}, {m.InputWidth}]\n" +
                        $"Engine:      {m.InferenceEngine} (runtime={(m.RuntimeInstalled ? "installed" : "not installed")})\n" +
                        $"Thresholds:  confidence={m.ConfidenceThreshold:F2}, iou={m.IouThreshold:F2}\n" +
                        $"Classes:     {string.Join(", ", m.SupportedClasses)}";
                    CliCommandHelpers.WriteOutput(context, m, text);
                    return ExitCodes.Success;
                }
                case "set":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: model set <onnxPath> [--confidence 0.05..0.99] [--iou 0.10..0.95]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryGetDoubleOption(context, "confidence", out var conf, out int cErr)) return cErr;
                    if (!CliCommandHelpers.TryGetDoubleOption(context, "iou", out var iou, out int iErr)) return iErr;
                    context.NamedOptions.TryGetValue("role", out var role);

                    var res = await setModel.HandleAsync(new SetModelCommand(context.PositionalArgs[1], conf, iou, role), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Configured ONNX model '{res.Value.ModelName}' (conf={res.Value.ConfidenceThreshold:F2}, iou={res.Value.IouThreshold:F2}).");
                    return ExitCodes.Success;
                }
                case "threshold":
                {
                    if (context.PositionalArgs.Count < 2 || context.PositionalArgs.Count > 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: model threshold <confidence> [iou]", context.GlobalOptions.Json);

                    if (!double.TryParse(context.PositionalArgs[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double conf))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidNumber", $"Confidence '{context.PositionalArgs[1]}' must be numeric.", context.GlobalOptions.Json);

                    double? iou = null;
                    if (context.PositionalArgs.Count == 3)
                    {
                        if (!double.TryParse(context.PositionalArgs[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedIou))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidNumber", $"IoU '{context.PositionalArgs[2]}' must be numeric.", context.GlobalOptions.Json);
                        iou = parsedIou;
                    }

                    context.NamedOptions.TryGetValue("role", out var tRole);
                    var res = await setThreshold.HandleAsync(new SetModelThresholdCommand(conf, iou, tRole), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Updated thresholds: confidence={res.Value.ConfidenceThreshold:F2}, iou={res.Value.IouThreshold:F2}.");
                    return ExitCodes.Success;
                }
                case "reset":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

                    context.NamedOptions.TryGetValue("role", out var rRole);
                    var res = await resetModel.HandleAsync(new ResetModelCommand(rRole), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Reset ONNX model to built-in '{res.Value.ModelName}' (conf={res.Value.ConfidenceThreshold:F2}, iou={res.Value.IouThreshold:F2}).");
                    return ExitCodes.Success;
                }
                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown model subcommand '{sub}'. Use info, set, threshold, or reset.", context.GlobalOptions.Json);
            }
        }
    }
}

public sealed class RuntimeCliCommand : CliCommand
{
    private const string UsageText = "runtime <status|install|uninstall> [--provider directml|cpu] [--skip-model] [--keep-model] [--force]";

    public RuntimeCliCommand()
        : base(new CommandDescriptor(
            Verb: "runtime",
            Usage: UsageText,
            Description: "Inspects, installs, or deletes AppData-hosted ONNX Runtime native binaries and pretrained DocLayout-YOLO weights.",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg runtime status",
                "melomg runtime install",
                "melomg runtime install --provider cpu --skip-model",
                "melomg runtime uninstall"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "provider", "skip-model", "keep-model", "force"
            }))
    {
    }

    public sealed class Handler(
        GetRuntimeStatusHandler getStatus,
        InstallRuntimeHandler installRuntime,
        UninstallRuntimeHandler uninstallRuntime) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count == 0)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            string sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            switch (sub)
            {
                case "status":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

                    var res = await getStatus.HandleAsync(new GetRuntimeStatusQuery(), context.CancellationToken);
                    if (!res.IsSuccess)
                        return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    CliCommandHelpers.WriteOutput(context, res.Value, FormatStatus(res.Value));
                    return ExitCodes.Success;
                }

                case "install":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

                    string provider = context.NamedOptions.TryGetValue("provider", out var pVal) && !string.IsNullOrWhiteSpace(pVal)
                        ? pVal
                        : "directml";
                    bool includeModel = !context.NamedOptions.ContainsKey("skip-model");
                    bool force = context.NamedOptions.ContainsKey("force");

                    var res = await installRuntime.HandleAsync(
                        new InstallRuntimeCommand(provider, includeModel, force),
                        msg =>
                        {
                            if (!context.GlobalOptions.Silent && !context.GlobalOptions.Json)
                                context.Console.Error.WriteLine(msg);
                        },
                        context.CancellationToken);

                    if (!res.IsSuccess)
                        return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    CliCommandHelpers.WriteOutput(context, res.Value, FormatStatus(res.Value));
                    return ExitCodes.Success;
                }

                case "uninstall":
                {
                    if (context.PositionalArgs.Count != 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

                    bool keepModel = context.NamedOptions.ContainsKey("keep-model");
                    var res = await uninstallRuntime.HandleAsync(new UninstallRuntimeCommand(keepModel), context.CancellationToken);
                    if (!res.IsSuccess)
                        return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                    var u = res.Value;
                    double freedMb = u.FreedBytes / (1024.0 * 1024.0);
                    var sb = new StringBuilder();
                    sb.Append($"Removed {u.RemovedFileCount} file(s) ({freedMb:F2} MB freed)");
                    if (u.ResetModelToFallback)
                        sb.Append("; reverted active model to built-in fallback");
                    sb.Append('.');
                    if (u.PendingCleanupPaths.Count > 0)
                        sb.Append($" {u.PendingCleanupPaths.Count} locked file(s) scheduled for cleanup on next run.");

                    CliCommandHelpers.WriteOutput(context, u, sb.ToString());
                    return ExitCodes.Success;
                }

                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown runtime subcommand '{sub}'. Use status, install, or uninstall.", context.GlobalOptions.Json);
            }
        }

        private static string FormatStatus(OnnxRuntimeStatus s)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"ONNX Runtime:     {(s.IsInstalled ? $"installed (v{s.InstalledVersion}, provider={s.InstalledProvider})" : "not installed")}");
            sb.AppendLine($"Inference Engine: {s.ActiveInferenceEngine}");
            sb.AppendLine($"Runtime Dir:      {s.RuntimeDirectory}");
            sb.AppendLine($"Active Model:     {s.ActiveModelName ?? "(default)"} ({s.ActiveModelPath ?? "-"})");
            sb.AppendLine($"DocLayout Model:  {(s.PretrainedModelInstalled ? $"installed ({s.PretrainedModelPath})" : "not installed")}");
            sb.AppendLine($"Installed Size:   {s.TotalInstalledBytes / (1024.0 * 1024.0):F2} MB ({s.Files.Count} file(s))");
            foreach (var f in s.Files)
            {
                string shaShort = string.IsNullOrEmpty(f.Sha256) ? "-" : f.Sha256[..Math.Min(12, f.Sha256.Length)];
                sb.AppendLine($"  - {f.FileName,-38} {f.SizeBytes,10:N0} B  sha256:{shaShort}");
            }
            if (!string.IsNullOrWhiteSpace(s.DiagnosticMessage))
                sb.AppendLine($"Note:             {s.DiagnosticMessage}");
            return sb.ToString().TrimEnd();
        }
    }
}
