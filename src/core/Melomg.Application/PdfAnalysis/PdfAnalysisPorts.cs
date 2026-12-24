using Melomg.Application.Kernel;
using Melomg.Application.Models;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;
using Melomg.Domain.Models;

namespace Melomg.Application.PdfAnalysis;

public sealed record SourcePdfIdentity(
    string CanonicalPath,
    string Sha256,
    long FileSizeBytes,
    DateTimeOffset LastWriteTimeUtc);

public sealed record DetectedFigureCandidate(
    int PageNumber, FigureCategory Category, BoundingBox BoundingBox, double Confidence,
    string? Caption, string? Label, DetectionSource Source, BoundingBox? CaptionBoundingBox = null,
    string? VocabPrefix = null, string? FigureNumber = null);

public sealed record DetectedTextLabel(
    BoundingBox BoundingBox,
    string Text,
    double FontSize,
    IReadOnlyList<PdfPoint>? Quad = null);

public interface IPdfRenderSession : IAsyncDisposable
{
    int PageCount { get; }
    string RenderEngine { get; }
    Task<Result<RenderedRgbBitmap>> RenderPageAsync(int pageNumber, int dpi, CancellationToken cancellationToken = default);
    Task<Result<RenderedRgbBitmap>> RenderRegionAsync(
        int pageNumber, PdfPageInfo pageInfo, BoundingBox regionPts, int dpi, int paddingPx, CancellationToken cancellationToken = default);
}

public interface IPdfPageRenderer
{
    Task<Result<IPdfRenderSession>> OpenSessionAsync(string pdfPath, CancellationToken cancellationToken = default);
}

public interface IFigureLabelDetector
{
    Task<Result<IReadOnlyList<DetectedTextLabel>>> DetectLabelsInRegionAsync(
        string pdfPath, int pageNumber, BoundingBox regionPts, CancellationToken cancellationToken = default);
}

public sealed record DetectedSubPanel(
    string PanelLabel,
    BoundingBox BoundingBoxPts,
    double Confidence = 0.85);

public interface IPdfTableExtractor
{
    Task<Result<ExtractedTable>> ExtractTableAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        string? figureId = null,
        string? caption = null,
        string? tableNumber = null,
        CancellationToken cancellationToken = default);
}

public interface IPdfVectorExporter
{
    Task<Result<string?>> TryExportRegionSvgAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        CancellationToken cancellationToken = default);
}

public interface ISubPanelDetector
{
    Task<Result<IReadOnlyList<DetectedSubPanel>>> DetectSubPanelsAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        RenderedRgbBitmap? renderedRegion = null,
        CancellationToken cancellationToken = default);
}

public interface IPdfTextExtractor
{
    Task<Result<ExtractedTextDocument>> ExtractTextAsync(
        string pdfPath,
        string? documentId,
        IReadOnlyList<DocumentFigure>? knownFigures,
        DocumentTextExtractionOptions options,
        CancellationToken cancellationToken = default);
}

public sealed record PdfIngestionAnalysis(
    string SuggestedTitle, string Sha256Hash, IReadOnlyList<PdfPageInfo> Pages,
    IReadOnlyList<DetectedFigureCandidate> Candidates, OnnxModelMetadata ModelUsed,
    double EffectiveConfidenceThreshold, string InferenceEngine = "managed-fallback",
    IReadOnlyList<string>? ScannedVocabPrefixes = null,
    string? SourceCanonicalPath = null, long? SourceFileSizeBytes = null, DateTimeOffset? SourceLastWriteTimeUtc = null,
    string? NeuralDiagnostic = null);

public interface IPdfIngestionEngine
{
    Task<Result<SourcePdfIdentity>> ComputeSourcePdfIdentityAsync(
        string pdfPath, CancellationToken cancellationToken = default);
    Task<Result<PdfIngestionAnalysis>> AnalyzePdfAsync(
        string pdfPath, OnnxModelProfile modelProfile, double? confidenceOverride = null, OnnxRuntimeStatus? precomputedRuntimeStatus = null,
        Action<string, string, int?, int?, int?>? onProgress = null, CancellationToken cancellationToken = default);
    Task<Result> InitializeWorkspaceAsync(string workspaceDirectory, CancellationToken cancellationToken = default);
    Task<Result<string>> MovePdfToProjectDirectoryAsync(string sourcePdfPath, string projectDirectory, CancellationToken cancellationToken = default);
    Task<Result> VerifyPdfIntegrityAsync(string storedPdfPath, string expectedSha256, CancellationToken cancellationToken = default);
}
