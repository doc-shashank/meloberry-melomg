using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Extraction;

public sealed record AppliedMaskInfo(
    int Index, BoundingBox BoundingBoxPts, int PixelX, int PixelY, int PixelWidth, int PixelHeight,
    string? Text, string Style, string Source,
    double NormX = 0, double NormY = 0, double NormWidth = 0, double NormHeight = 0,
    bool AppliedToImage = true,
    IReadOnlyList<PdfPoint>? PixelPolygon = null,
    IReadOnlyList<PdfPoint>? NormalizedPolygon = null);

public interface IFigureContourSegmenter
{
    Task<IReadOnlyList<PdfPoint>?> TrySegmentFigureContourAsync(
        RenderedRgbBitmap bitmap, CancellationToken cancellationToken = default);
}

public interface IBitmapTextBoxDetector
{
    Task<IReadOnlyList<DetectedTextLabel>> DetectBitmapLabelsAsync(
        RenderedRgbBitmap bitmap, BoundingBox cropBoxPts, CancellationToken cancellationToken = default);
}

public sealed record RenderedPageArtifact(
    int PageNumber, string OutputImagePath, string Format, int Dpi, int PixelWidth, int PixelHeight,
    long FileSizeBytes, bool OverlayEnabled, int OverlayFigureCount, string RenderEngine,
    int Quality = ExtractionOptions.DefaultQuality);

public interface IPageSnapshotExporter
{
    Task<Result<IReadOnlyList<RenderedPageArtifact>>> ExportPagesAsync(
        PdfDocument document, IReadOnlyList<int> pageNumbers, RenderPageOptions options,
        string outputDirectory, CancellationToken cancellationToken = default);
}

public sealed record ExtractedFigureArtifact(
    string FigureId, int Index, int PageNumber, string OutputImagePath, string? MetadataJsonPath,
    string Format, int Dpi, int PaddingPx, int PixelWidth, int PixelHeight, long FileSizeBytes,
    bool IncludedCaption, string RenderEngine, IReadOnlyList<AppliedMaskInfo> AppliedMasks,
    int Quality = ExtractionOptions.DefaultQuality, string? FigureNumber = null, string? Label = null,
    string? Caption = null, double Confidence = 0, string? Category = null,
    PixelRect? ExactPixelBounds = null,
    IReadOnlyList<PdfPoint>? ContourPolygonPx = null,
    IReadOnlyList<PdfPoint>? ContourPolygonNormalized = null);

public interface IFigureImageExtractor
{
    Task<Result<ExtractedFigureArtifact>> ExtractFigureAsync(
        PdfDocument document, DocumentFigure figure, ExtractionOptions options, string outputDirectory, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<ExtractedFigureArtifact>>> ExtractFiguresAsync(
        PdfDocument document, IReadOnlyList<DocumentFigure> figures, ExtractionOptions options, string outputDirectory,
        Action<string, string, int?, int?, int?>? onProgress = null, CancellationToken cancellationToken = default);
    Task<Result<string>> WriteManifestAsync(
        PdfDocument document, IReadOnlyList<ExtractedFigureArtifact> artifacts, string outputDirectory, CancellationToken cancellationToken = default);
    Task<Result> VerifyExtractedImageAsync(string imagePath, CancellationToken cancellationToken = default);
}
