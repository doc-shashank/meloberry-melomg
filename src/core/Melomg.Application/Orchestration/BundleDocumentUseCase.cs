using System.Text.Json;
using System.Text.Json.Serialization;
using Melomg.Application.Documents;
using Melomg.Application.Extraction;
using Melomg.Application.Kernel;
using Melomg.Application.Models;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Orchestration;

public sealed record BundleDocumentCommand(
    string Target,
    string? OutputDirectory = null,
    string SplitMode = "heading",
    int SplitLevel = 2,
    int FolderThreshold = 2,
    string? HeadingQuery = null,
    string? Pages = null,
    bool IncludeImages = true,
    string AssetLayout = "assigned",
    string TableFormat = "both",
    string Format = "png",
    int? Dpi = null,
    string? Quality = null,
    int PaddingPx = ExtractionOptions.DefaultPaddingPx,
    bool IncludeCaption = false,
    bool IncludeCaptionsInText = false,
    bool ExcludeHeadersFooters = true,
    bool DeHyphenate = true,
    bool NormalizeLigatures = true,
    bool ObfuscateAllLabels = false,
    string? ObfuscateLabelPatterns = null,
    bool IgnoreSavedMasks = false,
    string? ObfuscateStyle = null,
    string? ObfuscateColorHex = null,
    bool DetectLabelsOnly = false,
    bool EmitCoords = false,
    bool TightBounds = false,
    bool TightLabelMasks = false,
    int? MaskPaddingPx = null,
    bool ExtractContour = false,
    bool SplitPanels = false,
    bool PreserveVectors = false,
    bool IncludeMetadata = false,
    bool RetainDatabase = false,
    bool Offline = false,
    string? ModelPath = null,
    double? ConfidenceThreshold = null,
    Action<string, string, int?, int?, int?>? OnProgress = null);

public sealed record BundleAssetEntry(
    string FigureId,
    string Category,
    string? FigureNumber,
    int PageNumber,
    string? Caption,
    string? ImagePath,
    string? MarkdownPath,
    string? CoordsPath,
    string? VectorSvgPath,
    string? ParentFigureId = null,
    string? PanelLabel = null);

public sealed record BundleSectionEntry(
    int Index,
    int Level,
    string Title,
    string Slug,
    bool IsFolder,
    IReadOnlyList<string> ParentHeadings,
    int StartPage,
    int EndPage,
    string ContentPath,
    string? FolderPath,
    int BlockCount,
    IReadOnlyList<BundleAssetEntry> Assets);

public sealed record BundleDocumentResponse(
    string DocumentId,
    string SourcePdfPath,
    string OutputDirectory,
    string SplitMode,
    int SplitLevel,
    int FolderThreshold,
    string AssetLayout,
    string TableFormat,
    int PageCount,
    int SectionCount,
    int AssetCount,
    string ManifestPath,
    string? BulkAssetsDirectory,
    IReadOnlyList<BundleSectionEntry> Sections);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BundleDocumentResponse))]
[JsonSerializable(typeof(IReadOnlyList<DocumentTextBlockDto>))]
[JsonSerializable(typeof(ExtractTextResponse))]
internal sealed partial class OrchestrationJsonContext : JsonSerializerContext;

public sealed class BundleDocumentHandler(
    AddressResolver resolver,
    IDocumentWorkspaceRepository repository,
    IFigureImageExtractor figureExtractor,
    IPdfTextExtractor textExtractor,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceFileSystem workspaceFileSystem,
    IIdGenerator idGenerator,
    IModelSettingsRepository modelSettings,
    IOnnxModelInspector modelInspector,
    IPdfIngestionEngine pdfEngine,
    IOnnxRuntimeManager runtimeManager,
    IDocumentCacheStore cacheStore)
{
    public async Task<Result<BundleDocumentResponse>> HandleAsync(
        BundleDocumentCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
            return FigureErrors.InvalidAddress(string.Empty, "Target PDF path or Doc_<id> is required.");

        string splitRaw = string.IsNullOrWhiteSpace(command.SplitMode) ? "heading" : command.SplitMode.Trim().ToLowerInvariant();
        SectionSplitMode splitMode = splitRaw switch
        {
            "heading" => SectionSplitMode.Heading,
            "page" => SectionSplitMode.Page,
            "none" => SectionSplitMode.None,
            _ => (SectionSplitMode)(-1)
        };
        if ((int)splitMode < 0)
            return FigureErrors.InvalidBundleOption($"Split mode '{command.SplitMode}' must be 'heading', 'page', or 'none'.");

        if (command.SplitLevel is < 1 or > 4)
            return FigureErrors.InvalidBundleOption($"Split level {command.SplitLevel} must be within [1..4].");
        if (command.FolderThreshold is < 1 or > 4)
            return FigureErrors.InvalidBundleOption($"Folder threshold {command.FolderThreshold} must be within [1..4].");

        if (!ExtractionOptions.TryParseAssetLayout(command.AssetLayout, out var assetLayout))
            return FigureErrors.InvalidBundleOption($"Asset layout '{command.AssetLayout}' must be 'assigned' or 'bulk'.");

        var extractOptsRes = ExtractionOptions.Create(
            command.Format,
            command.Dpi,
            command.PaddingPx,
            command.IncludeCaption,
            command.ObfuscateAllLabels,
            command.ObfuscateLabelPatterns,
            command.IgnoreSavedMasks,
            command.ObfuscateStyle,
            command.ObfuscateColorHex,
            command.Quality,
            command.IncludeMetadata,
            emitManifest: false,
            command.DetectLabelsOnly,
            command.TightBounds,
            command.ExtractContour,
            command.TableFormat,
            command.EmitCoords,
            command.TightLabelMasks,
            command.MaskPaddingPx,
            command.SplitPanels,
            command.PreserveVectors);
        if (!extractOptsRes.IsSuccess) return extractOptsRes.Error!;
        var extractOptions = extractOptsRes.Value;

        var textOptsRes = DocumentTextExtractionOptions.Create(
            command.Pages,
            format: "markdown",
            includeCaptions: command.IncludeCaptionsInText,
            excludeHeadersFooters: command.ExcludeHeadersFooters,
            deHyphenate: command.DeHyphenate,
            normalizeLigatures: command.NormalizeLigatures,
            headingQuery: command.HeadingQuery,
            headingLevel: null,
            includeTables: extractOptions.TableFormat != TableOutputFormat.Image);
        if (!textOptsRes.IsSuccess) return textOptsRes.Error!;
        var textOptions = textOptsRes.Value;

        command.OnProgress?.Invoke("bundle", $"Preparing bundle for '{Path.GetFileName(command.Target)}'...", null, null, 5);

        string target = command.Target.Trim();
        bool looksLikeId = !workingDirectoryProvider.FileExists(target) &&
                           !workingDirectoryProvider.DirectoryExists(target) &&
                           AddressResolver.LooksLikeEntityIdAddress(target);

        PdfDocument document;
        string? databasePath = null;
        string? tempWorkspace = null;
        bool createdTempWorkspace = false;

        try
        {
            if (looksLikeId)
            {
                var parsedRes = AddressResolver.Parse(target);
                if (!parsedRes.IsSuccess) return parsedRes.Error!;
                if (parsedRes.Value.Kind is not (AddressKind.Document or AddressKind.Page))
                    return FigureErrors.InvalidAddress(target, "Bundle expects a PDF path, Doc_<id>, or Doc_<id>#p<page>.");

                var docRes = await resolver.ResolveDocumentAsync(parsedRes.Value.DocumentId!, cancellationToken);
                if (!docRes.IsSuccess) return docRes.Error!;

                document = docRes.Value.Document;
                databasePath = docRes.Value.DatabasePath;
                if (parsedRes.Value.Kind == AddressKind.Page && parsedRes.Value.IndexOrPage.HasValue)
                    textOptions = textOptions with { Pages = [parsedRes.Value.IndexOrPage.Value] };
            }
            else
            {
                string fullPdfPath = Path.GetFullPath(target);
                if (!workingDirectoryProvider.FileExists(fullPdfPath))
                    return DocumentErrors.PdfFileNotFound(fullPdfPath);

                DocumentLookupContext? reused = null;
                if (command.RetainDatabase && string.IsNullOrWhiteSpace(command.ModelPath))
                {
                    var idRes = await pdfEngine.ComputeSourcePdfIdentityAsync(fullPdfPath, cancellationToken);
                    if (idRes.IsSuccess)
                    {
                        var existing = await repository.FindDocumentBySourcePdfAsync(
                            idRes.Value.CanonicalPath, idRes.Value.Sha256, idRes.Value.FileSizeBytes, idRes.Value.LastWriteTimeUtc, cancellationToken);
                        if (existing is not null && workingDirectoryProvider.FileExists(existing.Document.StoredPdfPath))
                            reused = existing;
                    }
                }

                if (reused is not null)
                {
                    document = reused.Document;
                    databasePath = reused.DatabasePath;
                }
                else
                {
                    command.OnProgress?.Invoke("ingest", $"Analyzing '{Path.GetFileName(fullPdfPath)}'...", null, null, 15);
                    var analysisRes = await PdfAnalysisOrchestratorHelper.PrepareAndAnalyzePdfAsync(
                        fullPdfPath, command.ModelPath, command.ConfidenceThreshold, command.Offline,
                        runtimeManager, modelSettings, modelInspector, pdfEngine, workingDirectoryProvider, command.OnProgress, cancellationToken);
                    if (!analysisRes.IsSuccess) return analysisRes.Error!;

                    var analysis = analysisRes.Value;
                    string docId = idGenerator.NewDocumentId();
                    tempWorkspace = command.RetainDatabase
                        ? Path.Combine(cacheStore.GetDocumentCacheRootDirectory(), docId)
                        : Path.Combine(Path.GetTempPath(), $"melomg_bundle_{docId}");
                    createdTempWorkspace = !command.RetainDatabase;

                    var docRes = PdfDocument.Create(
                        docId, analysis.SuggestedTitle, fullPdfPath, fullPdfPath, analysis.Sha256Hash, tempWorkspace,
                        analysis.ModelUsed.ModelName, analysis.EffectiveConfidenceThreshold, TimeProvider.System.GetUtcNow(),
                        analysis.Pages, WorkspaceMode.Standard, command.RetainDatabase, analysis.ScannedVocabPrefixes,
                        analysis.SourceCanonicalPath ?? fullPdfPath, analysis.Sha256Hash,
                        analysis.SourceFileSizeBytes, analysis.SourceLastWriteTimeUtc);
                    if (!docRes.IsSuccess) return docRes.Error!;

                    document = docRes.Value;
                    var popRes = PdfAnalysisOrchestratorHelper.PopulateFigures(document, analysis.Candidates, idGenerator);
                    if (!popRes.IsSuccess) return popRes.Error!;

                    if (command.RetainDatabase)
                    {
                        var initRes = await pdfEngine.InitializeWorkspaceAsync(tempWorkspace, cancellationToken);
                        if (!initRes.IsSuccess) return initRes.Error!;
                        await repository.CreateDocumentAsync(document, cancellationToken);
                        databasePath = Path.Combine(tempWorkspace, $"{document.Id}.db");
                    }
                }
            }

            string outRoot = string.IsNullOrWhiteSpace(command.OutputDirectory)
                ? Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), $"{DocumentSectionPartitioner.SanitizeSlug(document.Title)}_bundle")
                : workingDirectoryProvider.NormalizeDirectoryPath(command.OutputDirectory);
            workspaceFileSystem.EnsureDirectoryExists(outRoot);

            command.OnProgress?.Invoke("text", "Extracting document structure...", null, null, 40);
            var textRes = await textExtractor.ExtractTextAsync(
                document.StoredPdfPath,
                document.Id,
                document.Figures,
                textOptions,
                cancellationToken);
            if (!textRes.IsSuccess) return textRes.Error!;

            var allBlocks = textRes.Value.Blocks;
            var pageSet = textOptions.Pages is { Count: > 0 } ? new HashSet<int>(textOptions.Pages) : null;

            var sections = DocumentSectionPartitioner.Partition(
                allBlocks,
                splitMode,
                command.SplitLevel,
                command.FolderThreshold,
                command.HeadingQuery,
                document.PageCount);

            if (sections.Count == 0)
            {
                // Ensure PDFs with purely visual pages still produce a valid root section/page layout
                int fallbackStart = pageSet?.Min() ?? 1;
                int fallbackEnd = pageSet?.Max() ?? document.PageCount;
                sections =
                [
                    new DocumentSection(
                        Index: 1,
                        Level: 0,
                        Title: document.Title,
                        Slug: DocumentSectionPartitioner.SanitizeSlug(document.Title),
                        IsFolder: splitMode == SectionSplitMode.Page,
                        ParentHeadings: [],
                        StartPage: fallbackStart,
                        EndPage: fallbackEnd,
                        StartY: 0,
                        EndY: 10000,
                        Blocks: [])
                ];
            }

            var candidateFigures = document.Figures
                .Where(f => pageSet is null || pageSet.Contains(f.PageNumber))
                .ToList();

            var assignedMap = DocumentSectionPartitioner.AssignFiguresToSections(sections, candidateFigures);

            string? bulkDir = null;
            var bulkArtifactsByFigId = new Dictionary<string, List<ExtractedFigureArtifact>>(StringComparer.Ordinal);
            if (command.IncludeImages && candidateFigures.Count > 0 && assetLayout == BundleAssetLayout.Bulk)
            {
                bulkDir = Path.Combine(outRoot, "assets");
                workspaceFileSystem.EnsureDirectoryExists(bulkDir);
                command.OnProgress?.Invoke("extract", $"Extracting {candidateFigures.Count} figure(s)/table(s) into bulk folder...", null, candidateFigures.Count, 55);
                var bulkRes = await figureExtractor.ExtractFiguresAsync(document, candidateFigures, extractOptions, bulkDir, command.OnProgress, cancellationToken);
                if (!bulkRes.IsSuccess) return bulkRes.Error!;

                foreach (var art in bulkRes.Value)
                {
                    string ownerId = art.ParentFigureId ?? art.FigureId;
                    if (!bulkArtifactsByFigId.TryGetValue(ownerId, out var list))
                        bulkArtifactsByFigId[ownerId] = list = [];
                    list.Add(art);
                }
            }

            var sectionEntries = new List<BundleSectionEntry>(sections.Count);
            int totalAssets = 0;

            for (int sIdx = 0; sIdx < sections.Count; sIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sec = sections[sIdx];
                var secFigures = assignedMap.TryGetValue(sec.Index, out var flist) ? flist : [];

                string contentPath;
                string? folderPath = null;
                string assetTargetDir;

                if (sec.IsFolder)
                {
                    folderPath = Path.Combine(outRoot, sec.Slug);
                    workspaceFileSystem.EnsureDirectoryExists(folderPath);
                    contentPath = Path.Combine(folderPath, "content.md");
                    assetTargetDir = assetLayout == BundleAssetLayout.Assigned ? folderPath : (bulkDir ?? Path.Combine(outRoot, "assets"));
                }
                else
                {
                    contentPath = Path.Combine(outRoot, $"{sec.Slug}.md");
                    assetTargetDir = assetLayout == BundleAssetLayout.Assigned
                        ? Path.Combine(outRoot, $"{sec.Slug}_assets")
                        : (bulkDir ?? Path.Combine(outRoot, "assets"));
                }

                string contentDir = Path.GetDirectoryName(contentPath) ?? outRoot;
                var secArtifacts = new List<ExtractedFigureArtifact>();

                if (command.IncludeImages && secFigures.Count > 0)
                {
                    if (assetLayout == BundleAssetLayout.Bulk)
                    {
                        foreach (var fig in secFigures)
                        {
                            if (bulkArtifactsByFigId.TryGetValue(fig.Id, out var arts))
                                secArtifacts.AddRange(arts);
                        }
                    }
                    else
                    {
                        workspaceFileSystem.EnsureDirectoryExists(assetTargetDir);
                        var secExtRes = await figureExtractor.ExtractFiguresAsync(document, secFigures, extractOptions, assetTargetDir, null, cancellationToken);
                        if (!secExtRes.IsSuccess) return secExtRes.Error!;
                        secArtifacts.AddRange(secExtRes.Value);
                    }
                }

                var linkedAssets = new List<(DocumentFigure Figure, string RelativeImagePath, string? InlineTableMarkdown)>();
                var assetEntries = new List<BundleAssetEntry>(secArtifacts.Count);

                foreach (var art in secArtifacts)
                {
                    var ownerFig = document.FindFigure(art.ParentFigureId ?? art.FigureId);
                    string relImg = !string.IsNullOrWhiteSpace(art.OutputImagePath)
                        ? Path.GetRelativePath(contentDir, art.OutputImagePath).Replace('\\', '/')
                        : string.Empty;

                    // Inline markdown link only for primary figure artifacts (and subpanels)
                    if (ownerFig is not null && !string.IsNullOrWhiteSpace(relImg))
                    {
                        linkedAssets.Add((ownerFig, relImg, null));
                    }

                    assetEntries.Add(new BundleAssetEntry(
                        art.FigureId,
                        art.Category ?? ownerFig?.Category.ToString().ToLowerInvariant() ?? "figure",
                        art.FigureNumber ?? ownerFig?.FigureNumber,
                        art.PageNumber,
                        art.Caption ?? ownerFig?.Caption,
                        string.IsNullOrWhiteSpace(art.OutputImagePath) ? null : Path.GetRelativePath(outRoot, art.OutputImagePath).Replace('\\', '/'),
                        string.IsNullOrWhiteSpace(art.OutputMarkdownPath) ? null : Path.GetRelativePath(outRoot, art.OutputMarkdownPath).Replace('\\', '/'),
                        string.IsNullOrWhiteSpace(art.CoordsJsonPath) ? null : Path.GetRelativePath(outRoot, art.CoordsJsonPath).Replace('\\', '/'),
                        string.IsNullOrWhiteSpace(art.VectorSvgPath) ? null : Path.GetRelativePath(outRoot, art.VectorSvgPath).Replace('\\', '/'),
                        art.ParentFigureId,
                        art.PanelLabel));
                }

                totalAssets += assetEntries.Count;
                string markdown = sec.RenderMarkdown(linkedAssets);
                await workspaceFileSystem.WriteTextFileAsync(contentPath, markdown, cancellationToken);

                sectionEntries.Add(new BundleSectionEntry(
                    sec.Index,
                    sec.Level,
                    sec.Title,
                    sec.Slug,
                    sec.IsFolder,
                    sec.ParentHeadings,
                    sec.StartPage,
                    sec.EndPage,
                    Path.GetRelativePath(outRoot, contentPath).Replace('\\', '/'),
                    folderPath is null ? null : Path.GetRelativePath(outRoot, folderPath).Replace('\\', '/'),
                    sec.Blocks.Count,
                    assetEntries));
            }

            if (command.RetainDatabase && !string.IsNullOrWhiteSpace(databasePath))
                await repository.SaveDocumentAsync(document, cancellationToken);

            string manifestPath = Path.Combine(outRoot, "bundle_manifest.json");
            var response = new BundleDocumentResponse(
                document.Id,
                document.SourcePdfPath,
                outRoot,
                splitRaw,
                command.SplitLevel,
                command.FolderThreshold,
                ExtractionOptions.FormatAssetLayout(assetLayout),
                ExtractionOptions.FormatTableFormat(extractOptions.TableFormat),
                document.PageCount,
                sectionEntries.Count,
                totalAssets,
                manifestPath,
                bulkDir is null ? null : Path.GetRelativePath(outRoot, bulkDir).Replace('\\', '/'),
                sectionEntries);

            string manifestJson = JsonSerializer.Serialize(response, OrchestrationJsonContext.Default.BundleDocumentResponse);
            await workspaceFileSystem.WriteTextFileAsync(manifestPath, manifestJson, cancellationToken);

            command.OnProgress?.Invoke("done", $"Bundled {sectionEntries.Count} section(s) and {totalAssets} asset(s).", sectionEntries.Count, sectionEntries.Count, 100);
            return response;
        }
        finally
        {
            if (createdTempWorkspace && !string.IsNullOrWhiteSpace(tempWorkspace))
                workspaceFileSystem.TryDeleteDirectoryRecursive(tempWorkspace);
        }
    }
}
