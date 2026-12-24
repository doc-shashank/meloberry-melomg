using Melomg.Application.Kernel;
using Melomg.Application.Models;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Orchestration;

internal static class PdfAnalysisOrchestratorHelper
{
    public static async Task<Result<PdfIngestionAnalysis>> PrepareAndAnalyzePdfAsync(
        string fullPdfPath,
        string? modelPath,
        double? confidenceThreshold,
        bool offline,
        IOnnxRuntimeManager runtimeManager,
        IModelSettingsRepository modelSettings,
        IOnnxModelInspector modelInspector,
        IPdfIngestionEngine pdfEngine,
        IWorkingDirectoryProvider workingDirectoryProvider,
        Action<string, string, int?, int?, int?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var runtimeStatus = await runtimeManager.EnsureReadyForInferenceAsync(
            allowAutoInstall: !offline,
            onProgress: onProgress is null ? null : msg => onProgress("runtime", msg, null, null, null),
            requirePretrainedModel: string.IsNullOrWhiteSpace(modelPath),
            cancellationToken: cancellationToken);
        if (string.IsNullOrWhiteSpace(modelPath))
            await RuntimeModelActivationHelper.TryPromotePretrainedModelAsync(modelSettings, modelInspector, workingDirectoryProvider, runtimeStatus, cancellationToken);

        var modelResult = await ModelResolutionHelper.ResolveEffectiveModelAsync(modelPath, confidenceThreshold, modelSettings, modelInspector, cancellationToken);
        if (!modelResult.IsSuccess) return modelResult.Error!;

        return await pdfEngine.AnalyzePdfAsync(fullPdfPath, modelResult.Value, confidenceThreshold, runtimeStatus, onProgress, cancellationToken);
    }

    public static Result PopulateFigures(PdfDocument document, IReadOnlyList<DetectedFigureCandidate> candidates, IIdGenerator idGenerator)
    {
        foreach (var c in candidates)
        {
            var addResult = document.AddFigure(
                idGenerator.NewFigureId(), c.PageNumber, c.Category, c.BoundingBox, c.Confidence,
                c.Caption, c.Label, c.Source, targetIndex: null, captionBoundingBox: c.CaptionBoundingBox,
                vocabPrefix: c.VocabPrefix, figureNumber: c.FigureNumber);
            if (!addResult.IsSuccess) return addResult.Error!;
        }
        return Result.Success();
    }
}
