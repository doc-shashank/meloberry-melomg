using System.Text.Json.Serialization;
using Melomg.Application.Extraction;
using Melomg.Domain.Documents;

namespace Melomg.Infrastructure.Extraction;

internal sealed record FigureSidecarMetadata(
    string FigureId, string DocumentId, int Index, int PageNumber, int PageFigureIndex,
    string Category, double Confidence, string Source, string RenderEngine, string? Label,
    string? VocabPrefix, string? FigureNumber, string? Caption,
    bool IncludedCaption, BoundingBox BoundingBoxPts, BoundingBox? CaptionBoundingBoxPts,
    BoundingBox EffectiveCropBoxPts, int PixelWidth, int PixelHeight, int Dpi, int Quality,
    int PaddingPx, string Format, IReadOnlyList<AppliedMaskInfo> AppliedMasks, string OutputImagePath,
    DateTimeOffset ExtractedAtUtc,
    PixelRect? ExactPixelBounds = null,
    IReadOnlyList<PdfPoint>? ContourPolygonPx = null,
    IReadOnlyList<PdfPoint>? ContourPolygonNormalized = null,
    string? OutputMarkdownPath = null,
    string? CoordsJsonPath = null,
    string? VectorSvgPath = null);

internal sealed record FigureManifestEntry(
    string FigureId,
    string? Num,
    int Page,
    string Category,
    string? Label,
    string? Caption,
    double Confidence,
    string Path,
    string FileName,
    int WidthPx,
    int HeightPx,
    string? MarkdownPath = null,
    string? CoordsPath = null,
    string? VectorSvgPath = null,
    string? ParentFigureId = null,
    string? PanelLabel = null);

internal sealed record FigureManifestDocument(
    string DocumentId,
    DateTimeOffset GeneratedAtUtc,
    string OutputDirectory,
    Dictionary<string, FigureManifestEntry> Figures);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(FigureSidecarMetadata))]
internal sealed partial class FigureMetadataJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FigureManifestDocument))]
internal sealed partial class FigureManifestJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ImageCoordinatesDocument))]
internal sealed partial class ImageCoordinatesJsonContext : JsonSerializerContext;
