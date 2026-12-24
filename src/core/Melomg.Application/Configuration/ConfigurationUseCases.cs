using Melomg.Application.Documents;
using Melomg.Application.Models;
using Melomg.Domain.Configuration;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Configuration;

public sealed record MelomgDefaultsDto(
    string Format,
    int Dpi,
    string Quality,
    int PaddingPx,
    bool IncludeCaption,
    bool IncludeMetadata,
    bool EmitManifest,
    bool TightBounds,
    bool ExtractContour,
    string MaskStyle,
    string MaskColorHex,
    string MaskMode,
    bool PreferPolygonMasks,
    string DefaultProvider,
    bool AutoInstallRuntime,
    bool OfflineByDefault,
    string TextFormat,
    bool ExcludeHeadersFooters,
    bool DeHyphenate,
    bool NormalizeLigatures,
    bool TightLabelMasks = false,
    int MaskPaddingPx = ExtractionOptions.DefaultMaskPaddingPx,
    bool EmitCoords = false,
    string TableFormat = "image",
    bool SplitPanels = false,
    bool PreserveVectors = false)
{
    public static MelomgDefaultsDto FromDomain(MelomgDefaultsProfile p) => new(
        p.Format,
        p.Dpi,
        p.Quality,
        p.PaddingPx,
        p.IncludeCaption,
        p.IncludeMetadata,
        p.EmitManifest,
        p.TightBounds,
        p.ExtractContour,
        FigureLabelMask.FormatStyle(p.MaskStyle),
        p.MaskColorHex,
        p.MaskMode == MaskOutputMode.MetadataOnly ? "metadata-only" : "apply",
        p.PreferPolygonMasks,
        p.DefaultProvider,
        p.AutoInstallRuntime,
        p.OfflineByDefault,
        p.TextFormat,
        p.ExcludeHeadersFooters,
        p.DeHyphenate,
        p.NormalizeLigatures,
        p.TightLabelMasks,
        p.MaskPaddingPx,
        p.EmitCoords,
        ExtractionOptions.FormatTableFormat(p.TableFormat),
        p.SplitPanels,
        p.PreserveVectors);
}

public sealed record GetDefaultsQuery();

public sealed class GetDefaultsHandler(IDefaultSettingsRepository repository)
{
    public async Task<Result<MelomgDefaultsDto>> HandleAsync(GetDefaultsQuery query, CancellationToken cancellationToken = default)
    {
        var profile = await repository.GetDefaultsAsync(cancellationToken);
        return MelomgDefaultsDto.FromDomain(profile);
    }
}

public sealed record UpdateDefaultsCommand(
    string? Format = null,
    int? Dpi = null,
    string? Quality = null,
    int? PaddingPx = null,
    bool? IncludeCaption = null,
    bool? IncludeMetadata = null,
    bool? EmitManifest = null,
    bool? TightBounds = null,
    bool? ExtractContour = null,
    string? MaskStyle = null,
    string? MaskColorHex = null,
    string? MaskMode = null,
    bool? PreferPolygonMasks = null,
    string? DefaultProvider = null,
    bool? AutoInstallRuntime = null,
    bool? OfflineByDefault = null,
    string? TextFormat = null,
    bool? ExcludeHeadersFooters = null,
    bool? DeHyphenate = null,
    bool? NormalizeLigatures = null,
    bool? TightLabelMasks = null,
    int? MaskPaddingPx = null,
    bool? EmitCoords = null,
    string? TableFormat = null,
    bool? SplitPanels = null,
    bool? PreserveVectors = null);

public sealed class UpdateDefaultsHandler(IDefaultSettingsRepository repository)
{
    public async Task<Result<MelomgDefaultsDto>> HandleAsync(UpdateDefaultsCommand command, CancellationToken cancellationToken = default)
    {
        var profile = await repository.GetDefaultsAsync(cancellationToken);
        var patchRes = profile.ApplyPatch(
            command.Format,
            command.Dpi,
            command.Quality,
            command.PaddingPx,
            command.IncludeCaption,
            command.IncludeMetadata,
            command.EmitManifest,
            command.TightBounds,
            command.ExtractContour,
            command.MaskStyle,
            command.MaskColorHex,
            command.MaskMode,
            command.PreferPolygonMasks,
            command.DefaultProvider,
            command.AutoInstallRuntime,
            command.OfflineByDefault,
            command.TextFormat,
            command.ExcludeHeadersFooters,
            command.DeHyphenate,
            command.NormalizeLigatures,
            command.TightLabelMasks,
            command.MaskPaddingPx,
            command.EmitCoords,
            command.TableFormat,
            command.SplitPanels,
            command.PreserveVectors);
        if (!patchRes.IsSuccess) return patchRes.Error!;

        await repository.SaveDefaultsAsync(profile, cancellationToken);
        return MelomgDefaultsDto.FromDomain(profile);
    }
}

public sealed record ResetDefaultsCommand();

public sealed class ResetDefaultsHandler(IDefaultSettingsRepository repository)
{
    public async Task<Result<MelomgDefaultsDto>> HandleAsync(ResetDefaultsCommand command, CancellationToken cancellationToken = default)
    {
        var defaults = await repository.ResetDefaultsAsync(cancellationToken);
        return MelomgDefaultsDto.FromDomain(defaults);
    }
}

public sealed record ControlPanelStateResponse(
    string Version,
    IReadOnlyList<string> Capabilities,
    MelomgDefaultsDto Defaults,
    ModelInfoResponse Model,
    OnnxRuntimeStatus Runtime,
    CacheStatusDto Cache);

public sealed class GetControlPanelStateHandler(
    GetDefaultsHandler getDefaults,
    GetModelInfoHandler getModel,
    GetRuntimeStatusHandler getRuntime,
    IDocumentCacheStore cacheStore)
{
    public async Task<Result<ControlPanelStateResponse>> HandleAsync(CancellationToken cancellationToken = default)
    {
        var defRes = await getDefaults.HandleAsync(new GetDefaultsQuery(), cancellationToken);
        if (!defRes.IsSuccess) return defRes.Error!;

        var modRes = await getModel.HandleAsync(new GetModelInfoQuery(), cancellationToken);
        if (!modRes.IsSuccess) return modRes.Error!;

        var rtRes = await getRuntime.HandleAsync(new GetRuntimeStatusQuery(), cancellationToken);
        if (!rtRes.IsSuccess) return rtRes.Error!;

        var cache = await cacheStore.GetCacheStatusAsync(cancellationToken);
        return new ControlPanelStateResponse(
            MelomgVersion.Current,
            MelomgVersion.Capabilities,
            defRes.Value,
            modRes.Value,
            rtRes.Value,
            cache);
    }
}
