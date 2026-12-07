using System.Globalization;
using System.Text.Json;
using Melomg.Domain.Common;
using Melomg.Domain.Errors;

namespace Melomg.Domain.Documents;

/// <summary>
/// Closed 2D polygon in top-left PDF points (at least 3 vertices).
/// </summary>
public sealed record PolygonRegion(IReadOnlyList<PdfPoint> Points)
{
    public static Result<PolygonRegion> Create(IEnumerable<PdfPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var list = points.ToList();
        if (list.Count < 3)
            return FigureErrors.InvalidBoundingBox("Polygon must contain at least 3 vertices.");

        var rounded = new List<PdfPoint>(list.Count);
        foreach (var pt in list)
        {
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
                return FigureErrors.InvalidBoundingBox("Polygon vertex coordinates must be finite numbers.");
            if (pt.X < 0 || pt.Y < 0)
                return FigureErrors.InvalidBoundingBox("Polygon vertex coordinates must be non-negative.");
            rounded.Add(new PdfPoint(Math.Round(pt.X, 2), Math.Round(pt.Y, 2)));
        }

        double minX = rounded.Min(p => p.X);
        double maxX = rounded.Max(p => p.X);
        double minY = rounded.Min(p => p.Y);
        double maxY = rounded.Max(p => p.Y);
        if (maxX - minX < 0.5 || maxY - minY < 0.5)
            return FigureErrors.InvalidBoundingBox("Polygon must span at least 0.5 pts in both width and height.");

        return new PolygonRegion(rounded);
    }

    public Result ValidateWithinPage(double pageWidthPts, double pageHeightPts)
    {
        const double eps = 0.5;
        foreach (var pt in Points)
        {
            if (pt.X < -eps || pt.Y < -eps || pt.X > pageWidthPts + eps || pt.Y > pageHeightPts + eps)
                return FigureErrors.BoundingBoxOutOfPageBounds(pt.X, pt.Y, 0, 0, pageWidthPts, pageHeightPts);
        }
        return Result.Success();
    }

    public BoundingBox ComputeBoundingBox()
    {
        double minX = Points.Min(p => p.X);
        double minY = Points.Min(p => p.Y);
        double maxX = Points.Max(p => p.X);
        double maxY = Points.Max(p => p.Y);
        return new BoundingBox(
            Math.Round(Math.Max(0, minX), 2),
            Math.Round(Math.Max(0, minY), 2),
            Math.Round(Math.Max(0.5, maxX - minX), 2),
            Math.Round(Math.Max(0.5, maxY - minY), 2));
    }

    public PolygonRegion ClampToPage(double pageWidthPts, double pageHeightPts) =>
        new(Points.Select(p => new PdfPoint(
            Math.Round(Math.Clamp(p.X, 0, pageWidthPts), 2),
            Math.Round(Math.Clamp(p.Y, 0, pageHeightPts), 2))).ToList());

    public static Result<PolygonRegion> TryParse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return FigureErrors.InvalidBoundingBox("Polygon specification cannot be empty.");

        string trimmed = raw.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return FigureErrors.InvalidBoundingBox("Polygon JSON must be an array of [x, y] pairs.");

                var pts = new List<PdfPoint>();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() == 2 &&
                        item[0].TryGetDouble(out double x) && item[1].TryGetDouble(out double y))
                    {
                        pts.Add(new PdfPoint(x, y));
                    }
                    else if (item.ValueKind == JsonValueKind.Object &&
                             item.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out double ox) &&
                             item.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out double oy))
                    {
                        pts.Add(new PdfPoint(ox, oy));
                    }
                    else
                    {
                        return FigureErrors.InvalidBoundingBox("Each polygon vertex must be [x, y] or {\"x\": ..., \"y\": ...}.");
                    }
                }
                return Create(pts);
            }
            catch (JsonException ex)
            {
                return FigureErrors.InvalidBoundingBox($"Invalid polygon JSON: {ex.Message}");
            }
        }

        // Semicolon-separated pairs: "x1,y1;x2,y2;x3,y3"
        var pairs = trimmed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var parsedPts = new List<PdfPoint>(pairs.Length);
        foreach (var pair in pairs)
        {
            var coords = pair.Split(',', StringSplitOptions.TrimEntries);
            if (coords.Length != 2 ||
                !double.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                !double.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
            {
                return FigureErrors.InvalidBoundingBox($"Invalid polygon vertex '{pair}'. Expected 'x,y;x,y;...'.");
            }
            parsedPts.Add(new PdfPoint(x, y));
        }

        return Create(parsedPts);
    }
}
