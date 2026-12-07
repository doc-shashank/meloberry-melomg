using System.Diagnostics;
using System.Globalization;
using System.Text;
using Melomg.Application.Abstractions;
using Melomg.Application.UseCases.Config;
using Melomg.Cli.Abstractions;

namespace Melomg.Cli.Commands;

public sealed class ConfigCliCommand : CliCommand
{
    private const string UsageText = "config <ui|get|set|reset> [args...] [--no-wait] [--open] [--port <1024..65535>]";

    public ConfigCliCommand()
        : base(new CommandDescriptor(
            Verb: "config",
            Usage: UsageText,
            Description: "Launches the local webpage Control Panel (config ui) or gets/sets/resets persisted melomg defaults.",
            HandlerType: typeof(Handler),
            Examples:
            [
                "melomg config ui",
                "melomg config ui --open",
                "melomg config ui --no-wait --json",
                "melomg config get --json",
                "melomg config set dpi=240 format=png tightBounds=true",
                "melomg config reset"
            ],
            AllowedOptions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "no-wait", "open", "port"
            }))
    {
    }

    public sealed class Handler(
        GetDefaultsHandler getDefaults,
        UpdateDefaultsHandler updateDefaults,
        ResetDefaultsHandler resetDefaults,
        IControlPanelHost controlPanelHost) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Usage: {UsageText}", context.GlobalOptions.Json);

            string sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            bool hasUiOpts = context.NamedOptions.ContainsKey("no-wait") ||
                             context.NamedOptions.ContainsKey("open") ||
                             context.NamedOptions.ContainsKey("port");

            if (sub != "ui" && hasUiOpts)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidOption", "Options --no-wait, --open, and --port are only valid for 'config ui'.", context.GlobalOptions.Json);

            switch (sub)
            {
                case "ui":
                    return await HandleUiAsync(context);
                case "get":
                    return await HandleGetAsync(context);
                case "set":
                    return await HandleSetAsync(context);
                case "reset":
                    return await HandleResetAsync(context);
                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown config subcommand '{sub}'. Use ui, get, set, or reset.", context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleUiAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: melomg config ui [--no-wait] [--open] [--port <1024..65535>]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryGetIntOption(context, "port", out int? portOpt, out int portErr))
                return portErr;

            if (portOpt.HasValue && (portOpt.Value < 1024 || portOpt.Value > 65535))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidNumber", $"Port {portOpt.Value} must be within [1024..65535].", context.GlobalOptions.Json);

            bool noWait = context.NamedOptions.ContainsKey("no-wait");
            bool openBrowser = context.NamedOptions.ContainsKey("open");

            if (noWait)
            {
                string url = controlPanelHost.ReserveEphemeralUri(portOpt).AbsoluteUri;
                var payload = new ControlPanelLaunchPayload(url, Running: false);
                CliCommandHelpers.WriteOutput(context, payload, $"melomg Control Panel ready at {url}");
                return ExitCodes.Success;
            }

            var startRes = await controlPanelHost.StartAsync(portOpt, context.CancellationToken);
            if (!startRes.IsSuccess)
                return startRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            await using var handle = startRes.Value;
            string liveUrl = handle.BaseUrl.AbsoluteUri;

            if (openBrowser)
            {
                try { Process.Start(new ProcessStartInfo { FileName = liveUrl, UseShellExecute = true }); }
                catch { }
            }

            var runningPayload = new ControlPanelLaunchPayload(liveUrl, Running: true);
            CliCommandHelpers.WriteOutput(context, runningPayload, $"melomg Control Panel running at {liveUrl} — press Ctrl+C to stop.");
            context.Console.Out.Flush();

            await handle.Completion;
            return ExitCodes.Success;
        }

        private async Task<int> HandleGetAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: melomg config get [--json]", context.GlobalOptions.Json);

            var res = await getDefaults.HandleAsync(new GetDefaultsQuery(), context.CancellationToken);
            return CliCommandHelpers.Finish(context, res, FormatDefaults);
        }

        private async Task<int> HandleResetAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: melomg config reset [--json]", context.GlobalOptions.Json);

            var res = await resetDefaults.HandleAsync(new ResetDefaultsCommand(), context.CancellationToken);
            return CliCommandHelpers.Finish(context, res, d => $"Reset melomg defaults.\n{FormatDefaults(d)}");
        }

        private async Task<int> HandleSetAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: melomg config set <key=value> [key=value...]", context.GlobalOptions.Json);

            string? format = null, quality = null, naming = null, maskStyle = null, maskColor = null, maskMode = null, provider = null, textFormat = null;
            int? dpi = null, padding = null;
            bool? includeCaption = null, includeMetadata = null, emitManifest = null, tightBounds = null, extractContour = null;
            bool? preferPolygon = null, autoInstall = null, offline = null, excludeHf = null, deHyphenate = null, normLig = null;

            foreach (var rawPair in context.PositionalArgs.Skip(1))
            {
                int eq = rawPair.IndexOf('=');
                if (eq <= 0 || eq == rawPair.Length - 1)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid setting '{rawPair}'. Expected key=value.", context.GlobalOptions.Json);

                string key = rawPair[..eq].Trim().ToLowerInvariant().Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);
                string val = rawPair[(eq + 1)..].Trim();

                static bool TryParseBool(string s, out bool b)
                {
                    if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" || s.Equals("yes", StringComparison.OrdinalIgnoreCase) || s.Equals("on", StringComparison.OrdinalIgnoreCase))
                    { b = true; return true; }
                    if (s.Equals("false", StringComparison.OrdinalIgnoreCase) || s == "0" || s.Equals("no", StringComparison.OrdinalIgnoreCase) || s.Equals("off", StringComparison.OrdinalIgnoreCase))
                    { b = false; return true; }
                    b = false;
                    return false;
                }

                switch (key)
                {
                    case "format": format = val; break;
                    case "dpi":
                        if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidNumber", $"Invalid dpi '{val}'.", context.GlobalOptions.Json);
                        dpi = d; break;
                    case "quality": quality = val; break;
                    case "padding" or "paddingpx":
                        if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidNumber", $"Invalid padding '{val}'.", context.GlobalOptions.Json);
                        padding = p; break;
                    case "naming" or "namingmode": naming = val; break;
                    case "includecaption":
                        if (!TryParseBool(val, out bool ic)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for includeCaption.", context.GlobalOptions.Json);
                        includeCaption = ic; break;
                    case "includemetadata" or "meta":
                        if (!TryParseBool(val, out bool im)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for includeMetadata.", context.GlobalOptions.Json);
                        includeMetadata = im; break;
                    case "emitmanifest" or "manifest":
                        if (!TryParseBool(val, out bool em)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for emitManifest.", context.GlobalOptions.Json);
                        emitManifest = em; break;
                    case "tightbounds":
                        if (!TryParseBool(val, out bool tb)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for tightBounds.", context.GlobalOptions.Json);
                        tightBounds = tb; break;
                    case "extractcontour" or "contour":
                        if (!TryParseBool(val, out bool ec)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for extractContour.", context.GlobalOptions.Json);
                        extractContour = ec; break;
                    case "maskstyle": maskStyle = val; break;
                    case "maskcolor" or "maskcolorhex": maskColor = val; break;
                    case "maskmode": maskMode = val; break;
                    case "preferpolygonmasks" or "preferpolygons":
                        if (!TryParseBool(val, out bool pp)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for preferPolygonMasks.", context.GlobalOptions.Json);
                        preferPolygon = pp; break;
                    case "defaultprovider" or "provider": provider = val; break;
                    case "autoinstallruntime" or "autoinstall":
                        if (!TryParseBool(val, out bool ai)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for autoInstallRuntime.", context.GlobalOptions.Json);
                        autoInstall = ai; break;
                    case "offlinebydefault" or "offline":
                        if (!TryParseBool(val, out bool off)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for offlineByDefault.", context.GlobalOptions.Json);
                        offline = off; break;
                    case "textformat": textFormat = val; break;
                    case "excludeheadersfooters":
                        if (!TryParseBool(val, out bool ehf)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for excludeHeadersFooters.", context.GlobalOptions.Json);
                        excludeHf = ehf; break;
                    case "dehyphenate":
                        if (!TryParseBool(val, out bool dh)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for deHyphenate.", context.GlobalOptions.Json);
                        deHyphenate = dh; break;
                    case "normalizeligatures":
                        if (!TryParseBool(val, out bool nl)) return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid boolean '{val}' for normalizeLigatures.", context.GlobalOptions.Json);
                        normLig = nl; break;
                    default:
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown config key '{rawPair[..eq].Trim()}'.", context.GlobalOptions.Json);
                }
            }

            var res = await updateDefaults.HandleAsync(new UpdateDefaultsCommand(
                format, dpi, quality, padding, naming,
                includeCaption, includeMetadata, emitManifest, tightBounds, extractContour,
                maskStyle, maskColor, maskMode, preferPolygon,
                provider, autoInstall, offline,
                textFormat, excludeHf, deHyphenate, normLig), context.CancellationToken);

            return CliCommandHelpers.Finish(context, res, d => $"Updated melomg defaults.\n{FormatDefaults(d)}");
        }

        private static string FormatDefaults(MelomgDefaultsDto d)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Extraction:  format={d.Format}, dpi={d.Dpi}, quality={d.Quality}, padding={d.PaddingPx}px, naming={d.NamingMode}");
            sb.AppendLine($"Boundaries:  tightBounds={d.TightBounds}, extractContour={d.ExtractContour}, includeCaption={d.IncludeCaption}, meta={d.IncludeMetadata}, manifest={d.EmitManifest}");
            sb.AppendLine($"Masking:     style={d.MaskStyle}, color={d.MaskColorHex}, mode={d.MaskMode}, preferPolygons={d.PreferPolygonMasks}");
            sb.AppendLine($"Runtime:     provider={d.DefaultProvider}, autoInstall={d.AutoInstallRuntime}, offlineByDefault={d.OfflineByDefault}");
            sb.AppendLine($"Text:        format={d.TextFormat}, excludeHeadersFooters={d.ExcludeHeadersFooters}, deHyphenate={d.DeHyphenate}, normalizeLigatures={d.NormalizeLigatures}");
            return sb.ToString().TrimEnd();
        }
    }
}
