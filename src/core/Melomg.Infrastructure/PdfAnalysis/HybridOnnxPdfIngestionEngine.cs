using System.Collections.Concurrent;
using System.Security.Cryptography;
using Melomg.Application.Kernel;
using Melomg.Application.Models;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;
using Melomg.Domain.Models;
using Melomg.Infrastructure.Kernel;
using Melomg.Infrastructure.Models;

namespace Melomg.Infrastructure.PdfAnalysis;

public sealed class HybridOnnxPdfIngestionEngine(
    OnnxProtobufEngine onnxEngine,
    IPdfPageRenderer pageRenderer,
    NativeOnnxRuntimeSessionHost? sessionHost = null,
    IOnnxRuntimeManager? runtimeManager = null) : IPdfIngestionEngine, IFigureLabelDetector
{
    private sealed record CachedPdfDocument(
        string FullPath,
        long FileLength,
        long LastWriteTimeUtcTicks,
        string Sha256,
        byte[] PdfBytes,
        PdfDocumentIndex Index,
        ConcurrentDictionary<int, ParsedPageScene> Scenes);

    private readonly Lock _sceneCacheLock = new();
    private CachedPdfDocument? _sceneCache;

    private async Task<Result<CachedPdfDocument>> GetOrBuildCachedDocumentAsync(
        string fullPath,
        byte[]? preloadedBytes = null,
        CancellationToken cancellationToken = default)
    {
        var fi = new FileInfo(fullPath);
        if (!fi.Exists)
            return DocumentErrors.PdfFileNotFound(fullPath);

        long fileLength = fi.Length;
        long lastWriteTicks = fi.LastWriteTimeUtc.Ticks;

        if (preloadedBytes is null)
        {
            lock (_sceneCacheLock)
            {
                if (_sceneCache is { } cached &&
                    string.Equals(cached.FullPath, fullPath, StringComparison.OrdinalIgnoreCase) &&
                    cached.FileLength == fileLength &&
                    cached.LastWriteTimeUtcTicks == lastWriteTicks)
                {
                    return cached;
                }
            }
        }

        byte[] pdfBytes = preloadedBytes ?? await File.ReadAllBytesAsync(fullPath, cancellationToken);
        if (!HasPdfSignature(pdfBytes))
            return DocumentErrors.InvalidPdfFormat(fullPath, "Missing '%PDF-' magic header.");

        string sha256 = ComputeSha256Hex(pdfBytes);
        lock (_sceneCacheLock)
        {
            if (_sceneCache is { } cached &&
                string.Equals(cached.FullPath, fullPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(cached.Sha256, sha256, StringComparison.Ordinal))
            {
                if (cached.FileLength != fileLength || cached.LastWriteTimeUtcTicks != lastWriteTicks)
                {
                    cached = cached with
                    {
                        FileLength = fileLength,
                        LastWriteTimeUtcTicks = lastWriteTicks,
                        PdfBytes = pdfBytes
                    };
                    _sceneCache = cached;
                }
                return cached;
            }
        }

        var indexResult = PdfObjectScanner.BuildPdfDocumentIndex(pdfBytes, fullPath);
        if (!indexResult.IsSuccess)
            return indexResult.Error!;

        var entry = new CachedPdfDocument(
            fullPath,
            pdfBytes.LongLength,
            lastWriteTicks,
            sha256,
            pdfBytes,
            indexResult.Value,
            new ConcurrentDictionary<int, ParsedPageScene>());

        lock (_sceneCacheLock)
            _sceneCache = entry;

        return entry;
    }

    internal async Task<Result<(int TotalPages, IReadOnlyList<ParsedPageScene> Scenes)>> GetOrParsePageScenesAsync(
        string pdfPath,
        IReadOnlyList<int>? requestedPages,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            return DocumentErrors.PdfFileNotFound(string.Empty);

        string fullPath = Path.GetFullPath(pdfPath.Trim());
        var cachedResult = await GetOrBuildCachedDocumentAsync(fullPath, preloadedBytes: null, cancellationToken);
        if (!cachedResult.IsSuccess)
            return cachedResult.Error!;

        var cachedDoc = cachedResult.Value;
        var docIndex = cachedDoc.Index;
        var sceneMap = cachedDoc.Scenes;
        int totalPages = docIndex.OrderedPageIds.Count;

        var targetPages = requestedPages is { Count: > 0 }
            ? requestedPages
            : Enumerable.Range(1, totalPages).ToList();

        var scenes = new List<ParsedPageScene>(targetPages.Count);
        foreach (int pageNum in targetPages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pageNum < 1 || pageNum > totalPages)
                return DocumentErrors.InvalidPageNumber(pageNum, totalPages);

            if (!sceneMap.TryGetValue(pageNum, out var scene) || scene is null)
            {
                var sceneRes = PdfContentStreamParser.ParseSinglePageScene(
                    cachedDoc.PdfBytes, docIndex, docIndex.OrderedPageIds[pageNum - 1], pageNum, fullPath);
                if (!sceneRes.IsSuccess) return sceneRes.Error!;
                scene = sceneRes.Value;
                sceneMap[pageNum] = scene;
            }
            scenes.Add(scene);
        }

        return (totalPages, scenes);
    }

    public async Task<Result<SourcePdfIdentity>> ComputeSourcePdfIdentityAsync(
        string pdfPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            return DocumentErrors.PdfFileNotFound(string.Empty);

        string canonical = PathFileHelpers.ResolveCanonicalFilePath(pdfPath);
        var fi = new FileInfo(canonical);
        if (!fi.Exists)
            return DocumentErrors.PdfFileNotFound(canonical);

        await using var fs = new FileStream(canonical, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, useAsync: true);
        byte[] header = new byte[1024];
        int headerRead = await fs.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        if (!HasPdfSignature(header.AsSpan(0, headerRead)))
            return DocumentErrors.InvalidPdfFormat(canonical, "Missing '%PDF-' magic header.");

        fs.Position = 0;
        byte[] hashBytes = await SHA256.HashDataAsync(fs, cancellationToken);
        string sha256 = Convert.ToHexStringLower(hashBytes);
        return new SourcePdfIdentity(canonical, sha256, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
    }

    public async Task<Result<PdfIngestionAnalysis>> AnalyzePdfAsync(
        string pdfPath,
        OnnxModelProfile modelProfile,
        double? confidenceOverride = null,
        OnnxRuntimeStatus? precomputedRuntimeStatus = null,
        Action<string, string, int?, int?, int?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            return DocumentErrors.PdfFileNotFound(string.Empty);

        var fullPath = Path.GetFullPath(pdfPath.Trim());
        if (!File.Exists(fullPath))
            return DocumentErrors.PdfFileNotFound(fullPath);

        double effectiveConfidence = confidenceOverride ?? modelProfile.ConfidenceThreshold;
        if (double.IsNaN(effectiveConfidence) || effectiveConfidence < 0.05 || effectiveConfidence > 0.99)
            return DocumentErrors.InvalidConfidenceThreshold(effectiveConfidence);

        OnnxModelMetadata modelMeta;
        if (modelProfile.IsBuiltIn)
        {
            modelMeta = new OnnxModelMetadata(
                modelProfile.ModelName,
                string.Empty,
                IsBuiltIn: true,
                modelProfile.IrVersion,
                modelProfile.OpsetVersion,
                "melomg-heuristic",
                modelProfile.InputWidth,
                modelProfile.InputHeight,
                "images",
                "detections",
                modelProfile.SupportedClasses,
                modelProfile.SupportedClasses);
        }
        else
        {
            var modelInspection = await onnxEngine.InspectAndValidateModelAsync(modelProfile.ModelPath, cancellationToken);
            if (!modelInspection.IsSuccess)
                return modelInspection.Error!;
            modelMeta = modelInspection.Value;
        }
        var cachedResult = await GetOrBuildCachedDocumentAsync(fullPath, preloadedBytes: null, cancellationToken);
        if (!cachedResult.IsSuccess)
            return cachedResult.Error!;

        var cachedDoc = cachedResult.Value;
        byte[] pdfBytes = cachedDoc.PdfBytes;
        var docIndex = cachedDoc.Index;
        var sceneMap = cachedDoc.Scenes;
        string sha256 = cachedDoc.Sha256;
        var allCandidates = new List<DetectedFigureCandidate>();
        var pageInfos = new List<PdfPageInfo>(docIndex.OrderedPageIds.Count);
        string actualInferenceEngine = "managed-fallback";
        string[] scannedPrefixes = [];
        string? neuralDiagnostic = null;

        IPdfRenderSession? renderSession = null;
        try
        {
            var sessionRes = await pageRenderer.OpenSessionAsync(fullPath, cancellationToken);
            if (sessionRes.IsSuccess && !string.IsNullOrWhiteSpace(sessionRes.Value.RenderEngine))
                renderSession = sessionRes.Value;
            else if (sessionRes.IsSuccess)
                await sessionRes.Value.DisposeAsync();

            var runtimeStatus = precomputedRuntimeStatus ??
                (runtimeManager is not null ? await runtimeManager.GetStatusAsync(cancellationToken) : null);
            bool useNativeOnnx = sessionHost is not null &&
                runtimeStatus is { IsInstalled: true } &&
                !modelProfile.IsBuiltIn &&
                File.Exists(modelMeta.ModelPath) &&
                renderSession is not null;

            var scenes = new List<(ParsedPageScene Scene, List<ParsedTextSpan> MergedTextSpans)>(docIndex.OrderedPageIds.Count);
            var scannedPrefixCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < docIndex.OrderedPageIds.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int pageNum = i + 1;
                if (!sceneMap.TryGetValue(pageNum, out var scene) || scene is null)
                {
                    var sceneResult = PdfContentStreamParser.ParseSinglePageScene(pdfBytes, docIndex, docIndex.OrderedPageIds[i], pageNum, fullPath);
                    if (!sceneResult.IsSuccess) return sceneResult.Error!;
                    scene = sceneResult.Value;
                    sceneMap[pageNum] = scene;
                }

                var mergedTextSpans = PageFigureDetector.MergeTextSpansOnSameLine(scene.TextSpans, maxGapPts: 14.0);
                scenes.Add((scene, mergedTextSpans));
                foreach (var span in mergedTextSpans)
                {
                    if (FigureNumberNormalizer.TryParseFigureCaption(span.Text, out var parsedCap))
                        scannedPrefixCounts[parsedCap.Prefix] = scannedPrefixCounts.GetValueOrDefault(parsedCap.Prefix) + 1;
                }
            }

            scannedPrefixes = scannedPrefixCounts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => kv.Key)
                .ToArray();
            string? dominantPrefix = scannedPrefixes.Length > 0 ? scannedPrefixes[0] : null;

            for (int i = 0; i < scenes.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int pageNum = i + 1;
                var (scene, mergedTextSpans) = scenes[i];
                RenderedRgbBitmap? pageBitmap = null;
                NeuralLayoutOutput? neuralLayout = null;

                if (renderSession is not null && pageNum <= renderSession.PageCount)
                {
                    int renderDpi = useNativeOnnx
                        ? Math.Clamp((int)Math.Round(Math.Max(modelMeta.InputWidth, modelMeta.InputHeight) * 72.0 / Math.Max(1.0, Math.Max(scene.PageInfo.WidthPts, scene.PageInfo.HeightPts))), 96, 150)
                        : 72;

                    var bmpRes = await renderSession.RenderPageAsync(pageNum, renderDpi, cancellationToken);
                    if (bmpRes.IsSuccess)
                        pageBitmap = bmpRes.Value;
                }

                if (useNativeOnnx && pageBitmap is not null && runtimeStatus is not null)
                {
                    if (sessionHost!.TryRunLayoutDetection(
                        runtimeStatus.RuntimeDirectory,
                        runtimeStatus.InstalledProvider,
                        modelMeta.ModelPath,
                        modelMeta.EmbeddedClasses,
                        pageBitmap,
                        effectiveConfidence,
                        modelProfile.IouThreshold,
                        out var detectedNeural,
                        out var pageEngine,
                        out var neuralError,
                        modelMeta.InputWidth,
                        modelMeta.InputHeight))
                    {
                        neuralLayout = detectedNeural;
                        actualInferenceEngine = pageEngine;
                    }
                    else
                    {
                        neuralDiagnostic ??= neuralError ?? "Native ONNX inference failed; falling back to heuristic detector.";
                        useNativeOnnx = false;
                    }
                }

                pageInfos.Add(scene.PageInfo);
                allCandidates.AddRange(PageFigureDetector.DetectFiguresOnPage(
                    onnxEngine, scene, mergedTextSpans, pageBitmap,
                    effectiveConfidence, modelProfile.IouThreshold, neuralLayout, dominantPrefix));

                int pct = scenes.Count > 0 ? Math.Clamp((int)Math.Round(15 + (pageNum / (double)scenes.Count) * 80.0), 15, 95) : 95;
                onProgress?.Invoke("infer", $"Processed page {pageNum}/{scenes.Count}...", pageNum, scenes.Count, pct);
            }
        }
        finally
        {
            if (renderSession is not null)
                await renderSession.DisposeAsync();
        }

        string canonicalPath = PathFileHelpers.ResolveCanonicalFilePath(fullPath);
        var fileInfo = new FileInfo(canonicalPath);
        return new PdfIngestionAnalysis(
            docIndex.SuggestedTitle, sha256, pageInfos, allCandidates, modelMeta,
            effectiveConfidence, actualInferenceEngine, scannedPrefixes, canonicalPath,
            fileInfo.Exists ? fileInfo.Length : pdfBytes.LongLength,
            fileInfo.Exists ? new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero) : null,
            neuralDiagnostic);
    }

    public async Task<Result<IReadOnlyList<DetectedTextLabel>>> DetectLabelsInRegionAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            return DocumentErrors.PdfFileNotFound(string.Empty);

        string fullPath = Path.GetFullPath(pdfPath.Trim());
        var cachedResult = await GetOrBuildCachedDocumentAsync(fullPath, preloadedBytes: null, cancellationToken);
        if (!cachedResult.IsSuccess)
            return cachedResult.Error!;

        var cachedDoc = cachedResult.Value;
        var docIndex = cachedDoc.Index;
        var sceneMap = cachedDoc.Scenes;
        if (pageNumber < 1 || pageNumber > docIndex.OrderedPageIds.Count)
            return DocumentErrors.InvalidPageNumber(pageNumber, docIndex.OrderedPageIds.Count);

        if (!sceneMap.TryGetValue(pageNumber, out var scene) || scene is null)
        {
            var sceneRes = PdfContentStreamParser.ParseSinglePageScene(cachedDoc.PdfBytes, docIndex, docIndex.OrderedPageIds[pageNumber - 1], pageNumber, fullPath);
            if (!sceneRes.IsSuccess)
                return sceneRes.Error!;
            scene = sceneRes.Value;
            sceneMap[pageNumber] = scene;
        }
        double pageW = scene.PageInfo.WidthPts;
        double pageH = scene.PageInfo.HeightPts;

        // Keep separate diagram labels unmerged across wide horizontal gaps
        var mergedLabels = PageFigureDetector.MergeTextSpansOnSameLine(scene.TextSpans, maxGapPts: 14.0);
        var labels = new List<DetectedTextLabel>();

        foreach (var span in mergedLabels)
        {
            var text = span.Text.Trim();
            if (text.Length == 0)
                continue;

            bool hasAlphaNum = text.Any(char.IsLetterOrDigit);
            if (!hasAlphaNum && text.Length <= 2)
                continue;

            double cx = span.X + span.Width * 0.5;
            double cy = span.Y + span.EffectiveHeight * 0.5;
            if (cx < regionPts.X - 2 || cx > regionPts.Right + 2 ||
                cy < regionPts.Y - 2 || cy > regionPts.Bottom + 2)
            {
                continue;
            }

            double bx = Math.Clamp(span.X, 0, Math.Max(0, pageW - 1));
            double by = Math.Clamp(span.Y, 0, Math.Max(0, pageH - 1));
            double bw = Math.Clamp(span.Width, 1, pageW - bx);
            double bh = Math.Clamp(span.EffectiveHeight, 1, pageH - by);

            labels.Add(new DetectedTextLabel(
                new BoundingBox(Math.Round(bx, 2), Math.Round(by, 2), Math.Round(bw, 2), Math.Round(bh, 2)),
                text,
                Math.Round(span.FontSize, 2),
                span.Quad is { } q && !q.IsAxisAligned() ? q.ToPoints() : null));
        }

        var ordered = labels
            .OrderBy(l => Math.Round(l.BoundingBox.Y / 6.0))
            .ThenBy(l => l.BoundingBox.X)
            .ToList();

        return Result<IReadOnlyList<DetectedTextLabel>>.Success(ordered);
    }

    public Task<Result> InitializeWorkspaceAsync(
        string workspaceDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(workspaceDirectory);
        Directory.CreateDirectory(Path.Combine(workspaceDirectory, "figures"));
        return Task.FromResult(Result.Success());
    }

    public async Task<Result<string>> MovePdfToProjectDirectoryAsync(
        string sourcePdfPath,
        string projectDirectory,
        CancellationToken cancellationToken = default)
    {
        var fullSource = Path.GetFullPath(sourcePdfPath.Trim());
        if (!File.Exists(fullSource))
            return DocumentErrors.PdfFileNotFound(fullSource);

        byte[] header = new byte[1024];
        int bytesRead;
        await using (var fs = new FileStream(fullSource, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bytesRead = await fs.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        }

        if (!HasPdfSignature(header.AsSpan(0, bytesRead)))
            return DocumentErrors.InvalidPdfFormat(fullSource, "Missing '%PDF-' magic header.");

        var fullProjectDir = Path.GetFullPath(projectDirectory.Trim());
        Directory.CreateDirectory(fullProjectDir);
        Directory.CreateDirectory(Path.Combine(fullProjectDir, "figures"));

        string destPath = Path.Combine(fullProjectDir, Path.GetFileName(fullSource));
        if (string.Equals(fullSource, destPath, StringComparison.OrdinalIgnoreCase))
            return destPath;

        if (File.Exists(destPath))
            return DocumentErrors.ProjectPdfAlreadyExists(destPath);

        try
        {
            File.Move(fullSource, destPath);
            return destPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DocumentErrors.PdfMoveFailed(fullSource, destPath, ex.Message);
        }
    }

    public async Task<Result> VerifyPdfIntegrityAsync(
        string storedPdfPath,
        string expectedSha256,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(storedPdfPath) || !File.Exists(storedPdfPath))
            return DocumentErrors.PdfFileNotFound(storedPdfPath ?? string.Empty);

        await using var fs = new FileStream(storedPdfPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, useAsync: true);
        byte[] header = new byte[1024];
        int headerRead = await fs.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        if (!HasPdfSignature(header.AsSpan(0, headerRead)))
            return DocumentErrors.InvalidPdfFormat(storedPdfPath, "Stored PDF lacks '%PDF-' header.");

        fs.Position = 0;
        byte[] hashBytes = await SHA256.HashDataAsync(fs, cancellationToken);
        string actualHash = Convert.ToHexStringLower(hashBytes);
        if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            string expectedPreview = expectedSha256 is { Length: > 12 }
                ? $"{expectedSha256[..12]}..."
                : (expectedSha256 ?? string.Empty);
            string actualPreview = actualHash.Length > 12 ? $"{actualHash[..12]}..." : actualHash;
            return DocumentErrors.InvalidPdfFormat(storedPdfPath, $"SHA-256 mismatch (expected {expectedPreview}, got {actualPreview}).");
        }

        return Result.Success();
    }

    private static bool HasPdfSignature(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8) return false;
        int searchLen = Math.Min(bytes.Length - 5, 1024);
        for (int i = 0; i <= searchLen; i++)
        {
            if (bytes[i] == '%' && bytes[i + 1] == 'P' && bytes[i + 2] == 'D' && bytes[i + 3] == 'F' && bytes[i + 4] == '-')
                return true;
        }
        return false;
    }

    private static string ComputeSha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
