using System.Globalization;
using System.Net;
using System.Text;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Infrastructure.PdfAnalysis;

/// <summary>
/// Exports raw PDF vector paths, rectangles, chemical bond strokes, and embedded vector text
/// within a figure region into a clean standalone SVG graphic when <c>--preserve-vectors</c> is enabled.
/// </summary>
public sealed class PdfVectorSvgExporter(
    HybridOnnxPdfIngestionEngine pdfEngine) : IPdfVectorExporter
{
    public async Task<Result<string?>> TryExportRegionSvgAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        CancellationToken cancellationToken = default)
    {
        var scenesRes = await pdfEngine.GetOrParsePageScenesAsync(pdfPath, [pageNumber], cancellationToken);
        if (!scenesRes.IsSuccess)
            return scenesRes.Error!;

        var scene = scenesRes.Value.Scenes.FirstOrDefault();
        if (scene is null)
            return DocumentErrors.InvalidPageNumber(pageNumber, scenesRes.Value.TotalPages);

        var shapesInRegion = scene.VectorShapes
            .Where(s =>
                s.Bounds.Right >= regionPts.X - 2.0 && s.Bounds.X <= regionPts.Right + 2.0 &&
                s.Bounds.Bottom >= regionPts.Y - 2.0 && s.Bounds.Y <= regionPts.Bottom + 2.0)
            .ToList();

        if (shapesInRegion.Count == 0)
            return Result<string?>.Success(null);

        var spansInRegion = scene.TextSpans
            .Where(t => !string.IsNullOrWhiteSpace(t.Text))
            .Where(t =>
            {
                double cx = t.X + t.Width * 0.5;
                double cy = t.Y + t.EffectiveHeight * 0.5;
                return cx >= regionPts.X - 2.0 && cx <= regionPts.Right + 2.0 &&
                       cy >= regionPts.Y - 2.0 && cy <= regionPts.Bottom + 2.0;
            })
            .ToList();

        string svg = BuildSvg(regionPts, shapesInRegion, spansInRegion);
        return Result<string?>.Success(svg);
    }

    internal static string BuildSvg(
        BoundingBox regionPts,
        IReadOnlyList<ParsedVectorShape> shapes,
        IReadOnlyList<ParsedTextSpan> textSpans)
    {
        double ox = regionPts.X;
        double oy = regionPts.Y;
        double w = Math.Max(1.0, regionPts.Width);
        double h = Math.Max(1.0, regionPts.Height);

        var sb = new StringBuilder(4096);
        sb.Append(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {w:F2} {h:F2}\" width=\"{w:F2}\" height=\"{h:F2}\">\n");
        sb.Append("  <rect width=\"100%\" height=\"100%\" fill=\"#ffffff\" />\n");
        sb.Append("  <g stroke=\"#111827\" stroke-width=\"1\" stroke-linecap=\"round\" stroke-linejoin=\"round\" fill=\"none\">\n");

        foreach (var shape in shapes)
        {
            if (shape.IsRectangle)
            {
                double rx = shape.Bounds.X - ox;
                double ry = shape.Bounds.Y - oy;
                string fill = shape.IsFilled ? "#e5e7eb" : "none";
                sb.Append(CultureInfo.InvariantCulture,
                    $"    <rect x=\"{rx:F2}\" y=\"{ry:F2}\" width=\"{shape.Bounds.Width:F2}\" height=\"{shape.Bounds.Height:F2}\" fill=\"{fill}\" />\n");
            }
            else if (shape.Segments is { Count: > 0 })
            {
                var pathData = new StringBuilder(shape.Segments.Count * 24);
                double? lastX = null;
                double? lastY = null;
                foreach (var seg in shape.Segments)
                {
                    double x1 = seg.X1 - ox;
                    double y1 = seg.Y1 - oy;
                    double x2 = seg.X2 - ox;
                    double y2 = seg.Y2 - oy;
                    if (!lastX.HasValue || Math.Abs(lastX.Value - x1) > 0.25 || Math.Abs(lastY!.Value - y1) > 0.25)
                        pathData.Append(CultureInfo.InvariantCulture, $"M{x1:F2} {y1:F2} ");
                    pathData.Append(CultureInfo.InvariantCulture, $"L{x2:F2} {y2:F2} ");
                    lastX = x2;
                    lastY = y2;
                }
                string fill = shape.IsFilled ? "#d1d5db" : "none";
                sb.Append($"    <path d=\"{pathData.ToString().TrimEnd()}\" fill=\"{fill}\" />\n");
            }
            else
            {
                double rx = shape.Bounds.X - ox;
                double ry = shape.Bounds.Y - oy;
                sb.Append(CultureInfo.InvariantCulture,
                    $"    <rect x=\"{rx:F2}\" y=\"{ry:F2}\" width=\"{shape.Bounds.Width:F2}\" height=\"{shape.Bounds.Height:F2}\" />\n");
            }
        }

        sb.Append("  </g>\n");

        if (textSpans.Count > 0)
        {
            sb.Append("  <g fill=\"#111827\" font-family=\"sans-serif\">\n");
            foreach (var span in textSpans)
            {
                double tx = span.X - ox;
                double ty = (span.Y - oy) + span.FontSize * 0.85;
                string weight = span.IsBold ? " font-weight=\"bold\"" : "";
                string style = span.IsItalic ? " font-style=\"italic\"" : "";
                string encoded = WebUtility.HtmlEncode(span.Text.Trim());
                sb.Append(CultureInfo.InvariantCulture,
                    $"    <text x=\"{tx:F2}\" y=\"{ty:F2}\" font-size=\"{span.FontSize:F2}\"{weight}{style}>{encoded}</text>\n");
            }
            sb.Append("  </g>\n");
        }

        sb.Append("</svg>\n");
        return sb.ToString();
    }
}
