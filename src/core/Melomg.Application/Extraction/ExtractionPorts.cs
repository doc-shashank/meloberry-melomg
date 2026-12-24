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

/// <summary>
/// Tool-agnostic coordinate entry for a detected element/label/mask inside an extracted image.
/// Written to lightweight standalone <c>&lt;stem&gt;.coords.json</c> files via <c>--coords</c>.
/// </summary>
public sealed record ImageElementCoordinate(
    string Id,
    string Kind,
    string? Text,
    string Source,
    bool AppliedToImage,
    string Style,
    double[] BboxPts,
    int[] BboxPx,
    double[] BboxNorm,
    IReadOnlyList<double[]>? PolygonPx = null,
    IReadOnlyList<double[]>? PolygonNorm = null);

public sealed record ImageCoordinatesDocument(
    string SchemaVersion,
    string FigureId,
    string DocumentId,
    int PageNumber,
    string Category,
    string ImageFile,
    int ImageWidthPx,
    int ImageHeightPx,
    int Dpi,
    IReadOnlyList<ImageElementCoordinate> Elements);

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
    IReadOnlyList<PdfPoint>? ContourPolygonNormalized = null,
    string? OutputMarkdownPath = null,
    string? CoordsJsonPath = null,
    string? VectorSvgPath = null,
    string? ParentFigureId = null,
    string? PanelLabel = null);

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
