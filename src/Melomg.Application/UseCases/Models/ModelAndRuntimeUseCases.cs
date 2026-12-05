using Melomg.Application.Abstractions;
using Melomg.Domain.Common;
using Melomg.Domain.Errors;
using Melomg.Domain.Models;

namespace Melomg.Application.UseCases.Models;

internal static class ModelResolutionHelper
{
    public static Result<OnnxModelProfile> CreateCustomFromMetadata(OnnxModelMetadata meta, double confidenceThreshold, double iouThreshold) =>
        OnnxModelProfile.CreateCustom(
            meta.ModelName, meta.ModelPath, confidenceThreshold, iouThreshold,
            meta.InputWidth, meta.InputHeight, meta.OpsetVersion, meta.IrVersion, meta.SupportedClasses);

    public static async Task<Result<OnnxModelProfile>> ResolveEffectiveModelAsync(
        string? explicitModelPath, double? confidenceOverride, IModelSettingsRepository modelSettings,
        IOnnxModelInspector modelInspector, CancellationToken cancellationToken)
    {
        var activeProfile = await modelSettings.GetActiveModelProfileAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(explicitModelPath))
        {
            var inspected = await modelInspector.InspectAndValidateModelAsync(explicitModelPath, cancellationToken);
            if (!inspected.IsSuccess) return inspected.Error!;
            return CreateCustomFromMetadata(inspected.Value, confidenceOverride ?? activeProfile.ConfidenceThreshold, activeProfile.IouThreshold);
        }

        if (!confidenceOverride.HasValue)
            return activeProfile;

        var clone = OnnxModelProfile.Rehydrate(
            activeProfile.ModelName, activeProfile.ModelPath, activeProfile.IsBuiltIn, activeProfile.ConfidenceThreshold,
            activeProfile.IouThreshold, activeProfile.InputWidth, activeProfile.InputHeight,
            activeProfile.OpsetVersion, activeProfile.IrVersion, activeProfile.SupportedClasses);
        var thresholdCheck = clone.SetThresholds(confidenceOverride.Value, null);
        return thresholdCheck.IsSuccess ? clone : thresholdCheck.Error!;
    }

    public static async Task<Result<PdfIngestionAnalysis>> PrepareAndAnalyzePdfAsync(
        string fullPdfPath, string? modelPath, double? confidenceThreshold, bool offline,
        IOnnxRuntimeManager runtimeManager, IModelSettingsRepository modelSettings,
        IOnnxModelInspector modelInspector, IPdfIngestionEngine pdfEngine, CancellationToken cancellationToken)
    {
        var runtimeStatus = await runtimeManager.EnsureReadyForInferenceAsync(
            allowAutoInstall: !offline,
            requirePretrainedModel: string.IsNullOrWhiteSpace(modelPath),
            cancellationToken: cancellationToken);
        if (string.IsNullOrWhiteSpace(modelPath))
            await RuntimeModelActivationHelper.TryPromotePretrainedModelAsync(modelSettings, modelInspector, runtimeStatus, cancellationToken);

        var modelResult = await ResolveEffectiveModelAsync(modelPath, confidenceThreshold, modelSettings, modelInspector, cancellationToken);
        if (!modelResult.IsSuccess) return modelResult.Error!;

        return await pdfEngine.AnalyzePdfAsync(fullPdfPath, modelResult.Value, confidenceThreshold, runtimeStatus, cancellationToken);
    }
}

internal static class RuntimeModelActivationHelper
{
    public static async Task TryPromotePretrainedModelAsync(
        IModelSettingsRepository modelSettings, IOnnxModelInspector modelInspector,
        OnnxRuntimeStatus status, CancellationToken cancellationToken)
    {
        if (!status.IsInstalled || !status.PretrainedModelInstalled ||
            string.IsNullOrWhiteSpace(status.PretrainedModelPath) || !File.Exists(status.PretrainedModelPath))
            return;

        var current = await modelSettings.GetActiveModelProfileAsync(cancellationToken);
        if (!current.IsBuiltIn) return;

        var inspected = await modelInspector.InspectAndValidateModelAsync(status.PretrainedModelPath, cancellationToken);
        if (!inspected.IsSuccess) return;

        var profileResult = ModelResolutionHelper.CreateCustomFromMetadata(inspected.Value, current.ConfidenceThreshold, current.IouThreshold);
        if (profileResult.IsSuccess)
            await modelSettings.SaveModelProfileAsync(profileResult.Value, cancellationToken);
    }

    public static async Task<OnnxRuntimeStatus> EnrichStatusAsync(
        OnnxRuntimeStatus status, IModelSettingsRepository modelSettings, CancellationToken cancellationToken)
    {
        var active = await modelSettings.GetActiveModelProfileAsync(cancellationToken);
        bool hasNeuralModel = status.IsInstalled &&
                              !active.IsBuiltIn &&
                              !string.IsNullOrWhiteSpace(active.ModelPath) &&
                              File.Exists(active.ModelPath);
        string effectiveEngine = hasNeuralModel ? status.ActiveInferenceEngine : "managed-fallback";
        return status with
        {
            ActiveModelName = active.ModelName,
            ActiveModelPath = active.ModelPath,
            ActiveInferenceEngine = effectiveEngine
        };
    }
}

public sealed record GetModelInfoQuery();

public sealed record ModelInfoResponse(
    string ModelName, string ModelPath, bool IsBuiltIn, double ConfidenceThreshold, double IouThreshold,
    int InputWidth, int InputHeight, int OpsetVersion, long IrVersion, IReadOnlyList<string> SupportedClasses,
    bool RuntimeInstalled = false, string InferenceEngine = "managed-fallback");

public sealed class GetModelInfoHandler(
    IModelSettingsRepository settingsRepository,
    IOnnxRuntimeManager runtimeManager)
{
    public async Task<Result<ModelInfoResponse>> HandleAsync(GetModelInfoQuery query, CancellationToken cancellationToken = default)
    {
        var profile = await settingsRepository.GetActiveModelProfileAsync(cancellationToken);
        var status = await runtimeManager.GetStatusAsync(cancellationToken);
        return ToResponse(profile, status);
    }

    internal static ModelInfoResponse ToResponse(OnnxModelProfile profile, OnnxRuntimeStatus? status = null)
    {
        bool rtInstalled = status?.IsInstalled ?? false;
        bool hasNeuralModel = rtInstalled &&
                              !profile.IsBuiltIn &&
                              !string.IsNullOrWhiteSpace(profile.ModelPath) &&
                              File.Exists(profile.ModelPath);
        string engine = hasNeuralModel ? status!.ActiveInferenceEngine : "managed-fallback";
        return new ModelInfoResponse(
            profile.ModelName, profile.ModelPath, profile.IsBuiltIn, profile.ConfidenceThreshold, profile.IouThreshold,
            profile.InputWidth, profile.InputHeight, profile.OpsetVersion, profile.IrVersion, profile.SupportedClasses,
            rtInstalled, engine);
    }
}

public sealed record SetModelCommand(string ModelPath, double? ConfidenceThreshold = null, double? IouThreshold = null);

public sealed class SetModelHandler(
    IModelSettingsRepository settingsRepository, IOnnxModelInspector modelInspector, IOnnxRuntimeManager runtimeManager)
{
    public async Task<Result<ModelInfoResponse>> HandleAsync(SetModelCommand command, CancellationToken cancellationToken = default)
    {
        var inspected = await modelInspector.InspectAndValidateModelAsync(command.ModelPath, cancellationToken);
        if (!inspected.IsSuccess) return inspected.Error!;

        var current = await settingsRepository.GetActiveModelProfileAsync(cancellationToken);
        var customResult = ModelResolutionHelper.CreateCustomFromMetadata(
            inspected.Value, command.ConfidenceThreshold ?? current.ConfidenceThreshold, command.IouThreshold ?? current.IouThreshold);
        if (!customResult.IsSuccess) return customResult.Error!;

        await settingsRepository.SaveModelProfileAsync(customResult.Value, cancellationToken);
        return GetModelInfoHandler.ToResponse(customResult.Value, await runtimeManager.GetStatusAsync(cancellationToken));
    }
}

public sealed record SetModelThresholdCommand(double ConfidenceThreshold, double? IouThreshold = null);

public sealed class SetModelThresholdHandler(IModelSettingsRepository settingsRepository, IOnnxRuntimeManager runtimeManager)
{
    public async Task<Result<ModelInfoResponse>> HandleAsync(SetModelThresholdCommand command, CancellationToken cancellationToken = default)
    {
        var profile = await settingsRepository.GetActiveModelProfileAsync(cancellationToken);
        var setResult = profile.SetThresholds(command.ConfidenceThreshold, command.IouThreshold);
        if (!setResult.IsSuccess) return setResult.Error!;

        await settingsRepository.SaveModelProfileAsync(profile, cancellationToken);
        return GetModelInfoHandler.ToResponse(profile, await runtimeManager.GetStatusAsync(cancellationToken));
    }
}

public sealed record ResetModelCommand();

public sealed class ResetModelHandler(IModelSettingsRepository settingsRepository, IOnnxRuntimeManager runtimeManager)
{
    public async Task<Result<ModelInfoResponse>> HandleAsync(ResetModelCommand command, CancellationToken cancellationToken = default)
    {
        var profile = await settingsRepository.ResetModelProfileAsync(cancellationToken);
        return GetModelInfoHandler.ToResponse(profile, await runtimeManager.GetStatusAsync(cancellationToken));
    }
}

public sealed record GetRuntimeStatusQuery();

public sealed class GetRuntimeStatusHandler(IOnnxRuntimeManager runtimeManager, IModelSettingsRepository modelSettings)
{
    public async Task<Result<OnnxRuntimeStatus>> HandleAsync(GetRuntimeStatusQuery query, CancellationToken cancellationToken = default)
    {
        var status = await runtimeManager.GetStatusAsync(cancellationToken);
        return Result<OnnxRuntimeStatus>.Success(await RuntimeModelActivationHelper.EnrichStatusAsync(status, modelSettings, cancellationToken));
    }
}

public sealed record InstallRuntimeCommand(string Provider = "directml", bool IncludeModel = true, bool Force = false);

public sealed class InstallRuntimeHandler(
    IOnnxRuntimeManager runtimeManager, IModelSettingsRepository modelSettings, IOnnxModelInspector modelInspector)
{
    public async Task<Result<OnnxRuntimeStatus>> HandleAsync(
        InstallRuntimeCommand command, Action<string>? onProgress = null, CancellationToken cancellationToken = default)
    {
        string normalizedProvider = (command.Provider ?? "directml").Trim().ToLowerInvariant();
        if (normalizedProvider is not ("directml" or "cpu"))
            return RuntimeErrors.InvalidProvider(command.Provider ?? string.Empty);

        var installResult = await runtimeManager.InstallAsync(
            new OnnxRuntimeInstallRequest(normalizedProvider, command.IncludeModel, command.Force), onProgress, cancellationToken);
        if (!installResult.IsSuccess) return installResult.Error!;

        await RuntimeModelActivationHelper.TryPromotePretrainedModelAsync(modelSettings, modelInspector, installResult.Value, cancellationToken);

        return Result<OnnxRuntimeStatus>.Success(
            await RuntimeModelActivationHelper.EnrichStatusAsync(installResult.Value, modelSettings, cancellationToken));
    }
}

public sealed record UninstallRuntimeCommand(bool KeepModel = false);

public sealed class UninstallRuntimeHandler(IOnnxRuntimeManager runtimeManager, IModelSettingsRepository modelSettings)
{
    public async Task<Result<OnnxRuntimeUninstallResult>> HandleAsync(UninstallRuntimeCommand command, CancellationToken cancellationToken = default)
    {
        var result = await runtimeManager.UninstallAsync(command.KeepModel, cancellationToken);
        if (!result.IsSuccess) return result.Error!;

        var currentModel = await modelSettings.GetActiveModelProfileAsync(cancellationToken);
        bool resetToFallback = false;
        if (!currentModel.IsBuiltIn && !File.Exists(currentModel.ModelPath))
        {
            await modelSettings.ResetModelProfileAsync(cancellationToken);
            resetToFallback = true;
        }

        return Result<OnnxRuntimeUninstallResult>.Success(result.Value with { ResetModelToFallback = resetToFallback });
    }
}
