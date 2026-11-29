using Melomg.Domain.Common;
using Melomg.Domain.Errors;

namespace Melomg.Domain.Documents;

public enum WorkspaceMode { Standard, Project }

public sealed class PdfDocument
{
    private readonly List<PdfPageInfo> _pages;
    private readonly List<DocumentFigure> _figures;
    private readonly List<string> _scannedVocabPrefixes;

    private PdfDocument(
        string id, string title, string sourcePdfPath, string storedPdfPath, string sha256Hash,
        string workingDirectory, string modelName, double confidenceThreshold, DateTimeOffset ingestedAtUtc,
        string? activeFigureId, WorkspaceMode mode, bool retainDatabase,
        List<PdfPageInfo> pages, List<DocumentFigure> figures, List<string> scannedVocabPrefixes,
        string sourceCanonicalPath, string sourceSha256, long? sourceFileSizeBytes, DateTimeOffset? sourceLastWriteTimeUtc)
    {
        Id = id; Title = title; SourcePdfPath = sourcePdfPath; StoredPdfPath = storedPdfPath;
        Sha256Hash = sha256Hash; SourceCanonicalPath = sourceCanonicalPath; SourceSha256 = sourceSha256;
        SourceFileSizeBytes = sourceFileSizeBytes; SourceLastWriteTimeUtc = sourceLastWriteTimeUtc;
        WorkingDirectory = workingDirectory; ModelName = modelName;
        ConfidenceThreshold = confidenceThreshold; IngestedAtUtc = ingestedAtUtc;
        ActiveFigureId = activeFigureId; Mode = mode;
        RetainDatabase = mode == WorkspaceMode.Project || retainDatabase;
        _pages = pages; _figures = figures; _scannedVocabPrefixes = scannedVocabPrefixes;
        Vocabulary = DocumentVocabulary.BuildFrom(_figures, _scannedVocabPrefixes);
    }

    public string Id { get; private set; }
    public string Title { get; private set; }
    public string SourcePdfPath { get; private set; }
    public string SourceCanonicalPath { get; private set; }
    public string StoredPdfPath { get; private set; }
    public string Sha256Hash { get; private set; }
    public string SourceSha256 { get; private set; }
    public long? SourceFileSizeBytes { get; private set; }
    public DateTimeOffset? SourceLastWriteTimeUtc { get; private set; }
    public int PageCount => _pages.Count;
    public string WorkingDirectory { get; private set; }
    public string ModelName { get; private set; }
    public double ConfidenceThreshold { get; private set; }
    public DateTimeOffset IngestedAtUtc { get; private set; }
    public string? ActiveFigureId { get; private set; }
    public WorkspaceMode Mode { get; private set; }
    public bool RetainDatabase { get; private set; }
    public DocumentVocabulary Vocabulary { get; private set; }
    public IReadOnlyList<PdfPageInfo> Pages => _pages;
    public IReadOnlyList<DocumentFigure> Figures => _figures;

    public static Result<PdfDocument> Create(
        string id, string title, string sourcePdfPath, string storedPdfPath, string sha256Hash,
        string workingDirectory, string modelName, double confidenceThreshold, DateTimeOffset ingestedAtUtc,
        IReadOnlyList<PdfPageInfo> pages, WorkspaceMode mode = WorkspaceMode.Standard, bool retainDatabase = false,
        IEnumerable<string>? scannedVocabPrefixes = null,
        string? sourceCanonicalPath = null, string? sourceSha256 = null,
        long? sourceFileSizeBytes = null, DateTimeOffset? sourceLastWriteTimeUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePdfPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(storedPdfPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256Hash);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);

        if (string.IsNullOrWhiteSpace(workingDirectory))
            return DocumentErrors.InvalidWorkingDirectory(workingDirectory ?? string.Empty);
        if (string.IsNullOrWhiteSpace(title))
            return DocumentErrors.EmptyTitle();
        if (confidenceThreshold < 0.05 || confidenceThreshold > 0.99 || double.IsNaN(confidenceThreshold))
            return DocumentErrors.InvalidConfidenceThreshold(confidenceThreshold);
        if (pages.Count == 0)
            return DocumentErrors.InvalidPdfFormat(sourcePdfPath, "Document contains 0 pages.");

        string trimmedSource = sourcePdfPath.Trim();
        string trimmedSha = sha256Hash.Trim();
        string resolvedCanonical = string.IsNullOrWhiteSpace(sourceCanonicalPath) ? trimmedSource : sourceCanonicalPath.Trim();
        string resolvedSourceSha = string.IsNullOrWhiteSpace(sourceSha256) ? trimmedSha : sourceSha256.Trim();

        return new PdfDocument(
            id.Trim(), title.Trim(), trimmedSource, storedPdfPath.Trim(), trimmedSha,
            workingDirectory.Trim(), modelName.Trim(), Math.Round(confidenceThreshold, 4), ingestedAtUtc,
            null, mode, retainDatabase, pages.OrderBy(p => p.PageNumber).ToList(), [],
            scannedVocabPrefixes?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList() ?? [],
            resolvedCanonical, resolvedSourceSha, sourceFileSizeBytes, sourceLastWriteTimeUtc);
    }

    public static PdfDocument Rehydrate(
        string id, string title, string sourcePdfPath, string storedPdfPath, string sha256Hash,
        string workingDirectory, string modelName, double confidenceThreshold, DateTimeOffset ingestedAtUtc,
        string? activeFigureId, IEnumerable<PdfPageInfo> pages, IEnumerable<DocumentFigure> figures,
        WorkspaceMode mode = WorkspaceMode.Standard, bool retainDatabase = false,
        IEnumerable<string>? scannedVocabPrefixes = null,
        string? sourceCanonicalPath = null, string? sourceSha256 = null,
        long? sourceFileSizeBytes = null, DateTimeOffset? sourceLastWriteTimeUtc = null)
    {
        var figureList = figures.ToList();
        IndexedListReorderer.SortInPlace(figureList);
        for (int i = 0; i < figureList.Count; i++)
            figureList[i].SetIndexInternal(i + 1);

        string resolvedCanonical = string.IsNullOrWhiteSpace(sourceCanonicalPath) ? sourcePdfPath : sourceCanonicalPath.Trim();
        string resolvedSourceSha = string.IsNullOrWhiteSpace(sourceSha256) ? sha256Hash : sourceSha256.Trim();

        var doc = new PdfDocument(
            id, title, sourcePdfPath, storedPdfPath, sha256Hash, workingDirectory, modelName,
            confidenceThreshold, ingestedAtUtc, activeFigureId, mode, retainDatabase,
            pages.OrderBy(p => p.PageNumber).ToList(), figureList,
            scannedVocabPrefixes?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList() ?? [],
            resolvedCanonical, resolvedSourceSha, sourceFileSizeBytes, sourceLastWriteTimeUtc);
        doc.RecalculatePageFigureIndices();
        return doc;
    }

    public void EnableDatabaseRetention() => RetainDatabase = true;

    public void RefreshVocabulary() =>
        Vocabulary = DocumentVocabulary.BuildFrom(_figures, _scannedVocabPrefixes);

    public void SetScannedVocabPrefixes(IEnumerable<string>? prefixes)
    {
        _scannedVocabPrefixes.Clear();
        if (prefixes is not null)
        {
            foreach (var p in prefixes.Where(s => !string.IsNullOrWhiteSpace(s)))
                _scannedVocabPrefixes.Add(p.Trim());
        }
        RefreshVocabulary();
    }

    public Result SetTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return DocumentErrors.EmptyTitle();
        Title = title.Trim();
        return Result.Success();
    }

    public PdfPageInfo? GetPage(int pageNumber) => _pages.FirstOrDefault(p => p.PageNumber == pageNumber);

    public Result<DocumentFigure> AddFigure(
        string figureId, int pageNumber, FigureCategory category, BoundingBox boundingBox, double confidence,
        string? caption, string? label, DetectionSource source, int? targetIndex = null,
        BoundingBox? captionBoundingBox = null, string? vocabPrefix = null, string? figureNumber = null)
    {
        var page = GetPage(pageNumber);
        if (page is null) return DocumentErrors.InvalidPageNumber(pageNumber, PageCount);

        var figResult = DocumentFigure.Create(
            figureId, Id, pageNumber, category, boundingBox, page, confidence, caption, label, source,
            captionBoundingBox, labelMasks: null, vocabPrefix: vocabPrefix, figureNumber: figureNumber);
        if (!figResult.IsSuccess) return figResult.Error!;

        var figure = figResult.Value;
        var insertResult = IndexedListReorderer.InsertAt(_figures, figure, targetIndex);
        if (!insertResult.IsSuccess) return insertResult.Error!;

        RecalculatePageFigureIndices();
        RefreshVocabulary();
        ActiveFigureId ??= figure.Id;
        return figure;
    }

    public Result RefreshDocumentSnapshot(
        string sha256Hash,
        IReadOnlyList<PdfPageInfo> pages,
        DateTimeOffset refreshedAtUtc,
        string? sourceCanonicalPath = null,
        long? sourceFileSizeBytes = null,
        DateTimeOffset? sourceLastWriteTimeUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256Hash);
        if (pages.Count == 0)
            return DocumentErrors.InvalidPdfFormat(StoredPdfPath, "Document contains 0 pages.");

        string trimmedSha = sha256Hash.Trim();
        Sha256Hash = trimmedSha;
        SourceSha256 = trimmedSha;
        if (!string.IsNullOrWhiteSpace(sourceCanonicalPath))
            SourceCanonicalPath = sourceCanonicalPath.Trim();
        if (sourceFileSizeBytes.HasValue)
            SourceFileSizeBytes = sourceFileSizeBytes;
        if (sourceLastWriteTimeUtc.HasValue)
            SourceLastWriteTimeUtc = sourceLastWriteTimeUtc;
        IngestedAtUtc = refreshedAtUtc;
        _pages.Clear();
        _pages.AddRange(pages.OrderBy(p => p.PageNumber));
        return Result.Success();
    }

    public Result ReplaceDetectedFigures(IEnumerable<DocumentFigure> detectedFigures, string modelName, double confidenceThreshold)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);
        if (confidenceThreshold < 0.05 || confidenceThreshold > 0.99 || double.IsNaN(confidenceThreshold))
            return DocumentErrors.InvalidConfidenceThreshold(confidenceThreshold);

        _figures.Clear();
        int idx = 1;
        foreach (var fig in detectedFigures)
        {
            fig.SetIndexInternal(idx++);
            _figures.Add(fig);
        }

        RecalculatePageFigureIndices();
        RefreshVocabulary();
        ModelName = modelName.Trim();
        ConfidenceThreshold = Math.Round(confidenceThreshold, 4);
        ActiveFigureId = _figures.FirstOrDefault()?.Id;
        return Result.Success();
    }

    public Result ActivateFigure(string figureId)
    {
        var fig = FindFigure(figureId);
        if (fig is null) return FigureErrors.NotFound(figureId);
        ActiveFigureId = fig.Id;
        return Result.Success();
    }

    public Result ReorderFigure(string figureId, int targetIndex, ReorderMode mode)
    {
        var res = IndexedListReorderer.Reorder(_figures, figureId, targetIndex, mode, FigureErrors.NotFound(figureId));
        if (!res.IsSuccess) return res.Error!;
        RecalculatePageFigureIndices();
        return Result.Success();
    }

    public Result DeleteFigure(string figureId)
    {
        var res = IndexedListReorderer.RemoveAndShiftUp(_figures, figureId, FigureErrors.NotFound(figureId));
        if (!res.IsSuccess) return res.Error!;

        RecalculatePageFigureIndices();
        RefreshVocabulary();
        if (string.Equals(ActiveFigureId, figureId, StringComparison.Ordinal))
            ActiveFigureId = _figures.FirstOrDefault()?.Id;
        return Result.Success();
    }

    public DocumentFigure? FindFigure(string figureId) =>
        _figures.FirstOrDefault(f => string.Equals(f.Id, figureId, StringComparison.Ordinal));

    public DocumentFigure? FindFigureByIndex(int oneBasedIndex) =>
        _figures.FirstOrDefault(f => f.Index == oneBasedIndex);

    public (IReadOnlyList<DocumentFigure> Matches, bool IsSubPanelExpansion) FindFiguresByNumber(string rawNumber, bool literal = false)
    {
        string norm = FigureNumberNormalizer.NormalizeLookupNumber(rawNumber, stripVisualPrefix: !literal);
        if (string.IsNullOrEmpty(norm))
            return ([], false);

        var exact = _figures
            .Where(f => string.Equals(f.NormalizedNumber, norm, StringComparison.Ordinal))
            .ToList();
        if (exact.Count > 0)
            return (exact, false);

        if (FigureNumberNormalizer.IsPureRoman(norm) || !char.IsDigit(norm[^1]))
            return ([], false);

        var subPanels = _figures
            .Where(f => f.NormalizedNumber is { } fn &&
                        fn.Length > norm.Length &&
                        fn.StartsWith(norm, StringComparison.Ordinal) &&
                        char.IsLetter(fn[norm.Length]))
            .ToList();

        return (subPanels, subPanels.Count > 0);
    }

    public void RecalculatePageFigureIndices()
    {
        var pageCounts = new Dictionary<int, int>();
        foreach (var fig in _figures)
        {
            pageCounts.TryGetValue(fig.PageNumber, out int current);
            int next = current + 1;
            pageCounts[fig.PageNumber] = next;
            fig.SetPageFigureIndexInternal(next);
        }
    }
}

public sealed record PdfPageInfo(int PageNumber, double WidthPts, double HeightPts, int RotationDegrees = 0)
{
    public static Result<PdfPageInfo> Create(int pageNumber, double widthPts, double heightPts, int rotationDegrees = 0)
    {
        if (pageNumber < 1)
            return DocumentErrors.InvalidPageNumber(pageNumber, Math.Max(1, pageNumber));
        if (!double.IsFinite(widthPts) || !double.IsFinite(heightPts))
            return FigureErrors.InvalidBoundingBox("Page width and height must be finite numbers.");

        double rw = Math.Round(widthPts, 2), rh = Math.Round(heightPts, 2);
        if (rw <= 0 || rh <= 0)
            return FigureErrors.InvalidBoundingBox("Page width and height must be positive (at least 0.01 pts).");

        return new PdfPageInfo(pageNumber, rw, rh, ((rotationDegrees % 360) + 360) % 360);
    }
}
