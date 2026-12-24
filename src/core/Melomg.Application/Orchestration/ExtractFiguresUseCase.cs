using Melomg.Application.Documents;
using Melomg.Application.Extraction;
using Melomg.Application.Kernel;
using Melomg.Application.Models;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Orchestration;

public sealed record ExtractFiguresCommand(
    string Target,
    IReadOnlyList<string>? Selectors = null,
    string? OutputDirectory = null,
    string Format = "png",
    int? Dpi = null,
    int PaddingPx = ExtractionOptions.DefaultPaddingPx,
    bool IncludeCaption = false,
    bool ObfuscateAllLabels = false,
    string? ObfuscateLabelPatterns = null,
    bool IgnoreSavedMasks = false,
    string? ObfuscateStyle = null,
    string? ObfuscateColorHex = null,
    string? Quality = null,
    bool IncludeMetadata = false,
    bool KeepOverlay = false,
    bool RetainDatabase = false,
    bool Offline = false,
    string? ModelPath = null,
    double? ConfidenceThreshold = null,
    bool EmitManifest = false,
    bool Quiet = false,
    bool Verbose = false,
    Action<string, string, int?, int?, int?>? OnProgress = null,
    bool DetectLabelsOnly = false,
    bool TightBounds = false,
    bool ExtractContour = false,
    string? TableFormat = null,
    bool EmitCoords = false,
    bool TightLabelMasks = false,
    int? MaskPaddingPx = null,
    bool SplitPanels = false,
    bool PreserveVectors = false);

public sealed record ExtractFiguresResponse(
    string DocumentId,
    string OutputDirectory,
    string Format,
    int Dpi,
    int PaddingPx,
    int Quality,
    bool IncludeCaption,
    string RenderEngine,
    int ExtractedCount,
    IReadOnlyList<ExtractedFigureArtifact>? Artifacts,
    int CleanedOverlayCount = 0,
    bool RetainedDatabase = true,
    DocumentVocabularyDto? Vocab = null,
    string? ManifestPath = null,
    bool? ReusedExisting = null);

public sealed class ExtractFiguresHandler(
    AddressResolver resolver,
    IDocumentWorkspaceRepository repository,
    IFigureImageExtractor figureExtractor,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceFileSystem workspaceFileSystem,
    IIdGenerator idGenerator,
    IModelSettingsRepository modelSettings,
    IOnnxModelInspector modelInspector,
    IPdfIngestionEngine pdfEngine,
    IOnnxRuntimeManager runtimeManager,
    IQaOverlayStore qaOverlayStore,
    IDocumentCacheStore cacheStore)
{
    public async Task<Result<ExtractFiguresResponse>> HandleAsync(ExtractFiguresCommand command, CancellationToken cancellationToken = default)
    {
        command.OnProgress?.Invoke("extract", $"Preparing extraction for '{Path.GetFileName(command.Target)}'...", null, null, 10);
        var optionsResult = ExtractionOptions.Create(
            command.Format, command.Dpi, command.PaddingPx, command.IncludeCaption, command.ObfuscateAllLabels,
            command.ObfuscateLabelPatterns, command.IgnoreSavedMasks, command.ObfuscateStyle, command.ObfuscateColorHex,
            command.Quality, command.IncludeMetadata, command.EmitManifest,
            command.DetectLabelsOnly, command.TightBounds, command.ExtractContour,
            command.TableFormat, command.EmitCoords, command.TightLabelMasks, command.MaskPaddingPx,
            command.SplitPanels, command.PreserveVectors);
        if (!optionsResult.IsSuccess) return optionsResult.Error!;

        if (string.IsNullOrWhiteSpace(command.Target))
            return FigureErrors.InvalidAddress(string.Empty, "Target address or PDF path is required.");

        var options = optionsResult.Value;
        string target = command.Target.Trim();

        // One-shot PDF extraction when target is a PDF file path (or not a Doc_/Fig_ address)
        bool looksLikeIdAddress = !workingDirectoryProvider.FileExists(target) &&
                                  !workingDirectoryProvider.DirectoryExists(target) &&
                                  AddressResolver.LooksLikeEntityIdAddress(target);
        if (!looksLikeIdAddress)
            return await HandleOneShotPdfAsync(target, command, options, cancellationToken);

        var resolvedRes = await resolver.ResolveTargetAsync(target, cancellationToken);
        if (!resolvedRes.IsSuccess) return resolvedRes.Error!;

        var resolved = resolvedRes.Value;
        var document = resolved.DocumentContext.Document;
        string workspaceStorageDir = resolved.DocumentContext.StorageDirectory;
        IReadOnlyList<DocumentFigure> targets;

        if (resolved.Address.Kind == AddressKind.Document)
        {
            if (command.Selectors is null || command.Selectors.Count == 0)
                return new Error("Cli.InvalidArgs", "Specify figure number(s) (e.g. '2.1'), 'all', or address '<docId>#<num>'.", ErrorType.Validation, Hint: $"Document '{document.Id}' has {document.Figures.Count} figure(s).");

            var selRes = AddressResolver.ResolveSelectors(document, command.Selectors);
            if (!selRes.IsSuccess) return selRes.Error!;
            targets = selRes.Value;
        }
        else
        {
            if (command.Selectors is { Count: > 0 })
            {
                return new Error(
                    "Cli.InvalidArgs",
                    $"Cannot combine extra selectors ({string.Join(", ", command.Selectors)}) with a specific target address '{target}'.",
                    ErrorType.Validation,
                    Hint: $"Pass selectors after the document ID instead: melomg extract {document.Id} <selector1> <selector2>");
            }
            targets = resolved.Figures;
        }

        if (targets.Count == 0)
            return FigureErrors.NoFiguresMatch(target);

        string outDir = string.IsNullOrWhiteSpace(command.OutputDirectory)
            ? (document.Mode == WorkspaceMode.Project
                ? Path.Combine(workspaceStorageDir, "figures")
                : workingDirectoryProvider.GetCurrentDirectory())
            : workingDirectoryProvider.NormalizeDirectoryPath(command.OutputDirectory);

        var extractResult = await figureExtractor.ExtractFiguresAsync(document, targets, options, outDir, command.OnProgress, cancellationToken);
        if (!extractResult.IsSuccess) return extractResult.Error!;
        command.OnProgress?.Invoke("done", $"Extracted {extractResult.Value.Count} figure(s).", extractResult.Value.Count, targets.Count, 100);

        var artifacts = extractResult.Value;
        RecordPrimaryExtractions(targets, artifacts);

        if (command.RetainDatabase && !document.RetainDatabase) document.EnableDatabaseRetention();

        bool retainDatabase = document.Mode == WorkspaceMode.Project || document.RetainDatabase || command.RetainDatabase;
        if (retainDatabase)
            await repository.SaveDocumentAsync(document, cancellationToken);

        string? manifestPath = null;
        if (options.EmitManifest)
        {
            var manRes = await figureExtractor.WriteManifestAsync(document, artifacts, outDir, cancellationToken);
            if (!manRes.IsSuccess) return manRes.Error!;
            manifestPath = manRes.Value;
        }

        int cleanedOverlays = !command.KeepOverlay ? qaOverlayStore.Cleanup(workspaceStorageDir) : 0;
        if (!retainDatabase) await repository.DiscardWorkspaceDatabaseAsync(document.Id, cancellationToken);

        return new ExtractFiguresResponse(
            document.Id, outDir, options.Format, options.Dpi, options.PaddingPx, options.Quality,
            options.IncludeCaption, artifacts.FirstOrDefault()?.RenderEngine ?? "pdfium",
            artifacts.Count, command.Quiet ? null : artifacts, cleanedOverlays, retainDatabase,
            DocumentVocabularyDto.FromDomain(document.Vocabulary), manifestPath);
    }

    private async Task<Result<ExtractFiguresResponse>> HandleOneShotPdfAsync(
        string pdfTarget,
        ExtractFiguresCommand command,
        ExtractionOptions options,
        CancellationToken cancellationToken)
    {
        if (command.Selectors is null || command.Selectors.Count == 0)
            return new Error("Cli.InvalidArgs", "One-shot PDF extraction requires figure number(s) (e.g. '2.1') or 'all'.", ErrorType.Validation, Hint: "Pass figure number(s) after the PDF path or run 'melomg ingest <pdf>' first.");

        string fullPdfPath = Path.GetFullPath(pdfTarget);

        // extract.dedupPdf: When --retain-db receives a .pdf, scan existing Doc_* stores for an exact SHA-256
        // (or canonical path + size/mtime) match and reuse automatically without re-ingesting.
        if (command.RetainDatabase && string.IsNullOrWhiteSpace(command.ModelPath))
        {
            var identityRes = await pdfEngine.ComputeSourcePdfIdentityAsync(fullPdfPath, cancellationToken);
            if (!identityRes.IsSuccess)
                return identityRes.Error!;

            var identity = identityRes.Value;
            var existingMatch = await repository.FindDocumentBySourcePdfAsync(
                identity.CanonicalPath,
                identity.Sha256,
                identity.FileSizeBytes,
                identity.LastWriteTimeUtc,
                cancellationToken);

            if (existingMatch is not null &&
                workingDirectoryProvider.FileExists(existingMatch.Document.StoredPdfPath) &&
                (!command.ConfidenceThreshold.HasValue ||
                 Math.Abs(existingMatch.Document.ConfidenceThreshold - command.ConfidenceThreshold.Value) < 0.0001))
            {
                var activeProfile = await modelSettings.GetActiveModelProfileAsync(cancellationToken);
                bool modelMatches = string.Equals(existingMatch.Document.ModelName, activeProfile.ModelName, StringComparison.OrdinalIgnoreCase);
                bool integrityOk = modelMatches;
                if (integrityOk && !string.Equals(
                    Path.GetFullPath(existingMatch.Document.StoredPdfPath),
                    Path.GetFullPath(identity.CanonicalPath),
                    StringComparison.OrdinalIgnoreCase))
                {
                    var verifyRes = await pdfEngine.VerifyPdfIntegrityAsync(existingMatch.Document.StoredPdfPath, identity.Sha256, cancellationToken);
                    integrityOk = verifyRes.IsSuccess;
                }

                if (integrityOk)
                    return await ExtractFromExistingDocumentAsync(existingMatch, command, options, reusedExisting: true, cancellationToken);
            }
        }

        command.OnProgress?.Invoke("parse", $"Analyzing '{Path.GetFileName(fullPdfPath)}'...", null, null, 5);
        var analysisResult = await PdfAnalysisOrchestratorHelper.PrepareAndAnalyzePdfAsync(
            fullPdfPath, command.ModelPath, command.ConfidenceThreshold, command.Offline,
            runtimeManager, modelSettings, modelInspector, pdfEngine, workingDirectoryProvider, command.OnProgress, cancellationToken);
        if (!analysisResult.IsSuccess) return analysisResult.Error!;

        var analysis = analysisResult.Value;
        string docId = idGenerator.NewDocumentId();
        string tempWorkspace = command.RetainDatabase
            ? Path.Combine(cacheStore.GetDocumentCacheRootDirectory(), docId)
            : Path.Combine(Path.GetTempPath(), $"melomg_oneshot_{docId}");

        bool persisted = false;
        try
        {
            var docResult = PdfDocument.Create(
                docId, analysis.SuggestedTitle, fullPdfPath, fullPdfPath, analysis.Sha256Hash, tempWorkspace,
                analysis.ModelUsed.ModelName, analysis.EffectiveConfidenceThreshold, TimeProvider.System.GetUtcNow(),
                analysis.Pages, WorkspaceMode.Standard, command.RetainDatabase, analysis.ScannedVocabPrefixes,
                analysis.SourceCanonicalPath ?? fullPdfPath, analysis.Sha256Hash,
                analysis.SourceFileSizeBytes, analysis.SourceLastWriteTimeUtc);
            if (!docResult.IsSuccess) return docResult.Error!;

            var document = docResult.Value;
            var popRes = PdfAnalysisOrchestratorHelper.PopulateFigures(document, analysis.Candidates, idGenerator);
            if (!popRes.IsSuccess) return popRes.Error!;

            var selRes = AddressResolver.ResolveSelectors(document, command.Selectors);
            if (!selRes.IsSuccess) return selRes.Error!;

            var targets = selRes.Value;
            if (command.RetainDatabase)
            {
                var initRes = await pdfEngine.InitializeWorkspaceAsync(tempWorkspace, cancellationToken);
                if (!initRes.IsSuccess) return initRes.Error!;
            }

            string outDir = string.IsNullOrWhiteSpace(command.OutputDirectory)
                ? workingDirectoryProvider.GetCurrentDirectory()
                : workingDirectoryProvider.NormalizeDirectoryPath(command.OutputDirectory);

            var extractResult = await figureExtractor.ExtractFiguresAsync(document, targets, options, outDir, command.OnProgress, cancellationToken);
            if (!extractResult.IsSuccess) return extractResult.Error!;
            command.OnProgress?.Invoke("done", $"Extracted {extractResult.Value.Count} figure(s).", extractResult.Value.Count, targets.Count, 100);

            var artifacts = extractResult.Value;
            if (command.RetainDatabase)
            {
                for (int i = 0; i < targets.Count && i < artifacts.Count; i++)
                    targets[i].RecordExtraction(artifacts[i].OutputImagePath);
                await repository.CreateDocumentAsync(document, cancellationToken);
                persisted = true;
            }

            string? manifestPath = null;
            if (options.EmitManifest)
            {
                var manRes = await figureExtractor.WriteManifestAsync(document, artifacts, outDir, cancellationToken);
                if (!manRes.IsSuccess) return manRes.Error!;
                manifestPath = manRes.Value;
            }

            return new ExtractFiguresResponse(
                document.Id, outDir, options.Format, options.Dpi, options.PaddingPx, options.Quality,
                options.IncludeCaption, artifacts.FirstOrDefault()?.RenderEngine ?? "pdfium",
                artifacts.Count, command.Quiet ? null : artifacts, CleanedOverlayCount: 0, RetainedDatabase: command.RetainDatabase,
                DocumentVocabularyDto.FromDomain(document.Vocabulary), manifestPath);
        }
        finally
        {
            if (!persisted)
            {
                workspaceFileSystem.TryDeleteDirectoryRecursive(tempWorkspace);
            }
        }
    }

    private async Task<Result<ExtractFiguresResponse>> ExtractFromExistingDocumentAsync(
        DocumentLookupContext lookup,
        ExtractFiguresCommand command,
        ExtractionOptions options,
        bool reusedExisting,
        CancellationToken cancellationToken)
    {
        var document = lookup.Document;
        var selRes = AddressResolver.ResolveSelectors(document, command.Selectors!);
        if (!selRes.IsSuccess) return selRes.Error!;

        var targets = selRes.Value;
        if (targets.Count == 0)
            return FigureErrors.NoFiguresMatch(string.Join(",", command.Selectors!));

        string outDir = string.IsNullOrWhiteSpace(command.OutputDirectory)
            ? (document.Mode == WorkspaceMode.Project
                ? Path.Combine(lookup.StorageDirectory, "figures")
                : workingDirectoryProvider.GetCurrentDirectory())
            : workingDirectoryProvider.NormalizeDirectoryPath(command.OutputDirectory);

        var extractResult = await figureExtractor.ExtractFiguresAsync(document, targets, options, outDir, command.OnProgress, cancellationToken);
        if (!extractResult.IsSuccess) return extractResult.Error!;
        command.OnProgress?.Invoke("done", $"Extracted {extractResult.Value.Count} figure(s).", extractResult.Value.Count, targets.Count, 100);

        var artifacts = extractResult.Value;
        RecordPrimaryExtractions(targets, artifacts);

        if (command.RetainDatabase && !document.RetainDatabase) document.EnableDatabaseRetention();

        await repository.SaveDocumentAsync(document, cancellationToken);

        string? manifestPath = null;
        if (options.EmitManifest)
        {
            var manRes = await figureExtractor.WriteManifestAsync(document, artifacts, outDir, cancellationToken);
            if (!manRes.IsSuccess) return manRes.Error!;
            manifestPath = manRes.Value;
        }

        int cleanedOverlays = !command.KeepOverlay ? qaOverlayStore.Cleanup(lookup.StorageDirectory) : 0;

        return new ExtractFiguresResponse(
            document.Id, outDir, options.Format, options.Dpi, options.PaddingPx, options.Quality,
            options.IncludeCaption, artifacts.FirstOrDefault()?.RenderEngine ?? "pdfium",
            artifacts.Count, command.Quiet ? null : artifacts, cleanedOverlays, RetainedDatabase: true,
            DocumentVocabularyDto.FromDomain(document.Vocabulary), manifestPath,
            ReusedExisting: reusedExisting ? true : null);
    }

    private static void RecordPrimaryExtractions(
        IReadOnlyList<DocumentFigure> targets,
        IReadOnlyList<ExtractedFigureArtifact> artifacts)
    {
        var byId = targets.ToDictionary(t => t.Id, StringComparer.Ordinal);
        foreach (var art in artifacts)
        {
            if (art.ParentFigureId is not null)
                continue;
            if (!byId.TryGetValue(art.FigureId, out var fig))
                continue;
            string? path = !string.IsNullOrWhiteSpace(art.OutputImagePath)
                ? art.OutputImagePath
                : art.OutputMarkdownPath;
            if (!string.IsNullOrWhiteSpace(path))
                fig.RecordExtraction(path);
        }
    }
}
