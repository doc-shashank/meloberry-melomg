using Melomg.Domain.Common;
using Melomg.Domain.Errors;

namespace Melomg.Domain.Documents;

public sealed record PdfPoint(double X, double Y);

public sealed record PdfQuad(PdfPoint P1, PdfPoint P2, PdfPoint P3, PdfPoint P4)
{
    public IReadOnlyList<PdfPoint> ToPoints() => [P1, P2, P3, P4];

    public bool IsAxisAligned(double angleToleranceDegrees = 1.0)
    {
        double dx = P2.X - P1.X;
        double dy = P2.Y - P1.Y;
        if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6)
            return true;

        double angleDeg = Math.Abs(Math.Atan2(dy, dx) * (180.0 / Math.PI));
        double mod90 = angleDeg % 90.0;
        return mod90 <= angleToleranceDegrees || (90.0 - mod90) <= angleToleranceDegrees;
    }

    public BoundingBox ToBoundingBox()
    {
        double minX = Math.Max(0, Math.Min(Math.Min(P1.X, P2.X), Math.Min(P3.X, P4.X)));
        double minY = Math.Max(0, Math.Min(Math.Min(P1.Y, P2.Y), Math.Min(P3.Y, P4.Y)));
        double maxX = Math.Max(minX + 0.5, Math.Max(Math.Max(P1.X, P2.X), Math.Max(P3.X, P4.X)));
        double maxY = Math.Max(minY + 0.5, Math.Max(Math.Max(P1.Y, P2.Y), Math.Max(P3.Y, P4.Y)));
        return new BoundingBox(Math.Round(minX, 2), Math.Round(minY, 2), Math.Round(maxX - minX, 2), Math.Round(maxY - minY, 2));
    }
}

public sealed record PixelRect(
    int PixelX,
    int PixelY,
    int PixelWidth,
    int PixelHeight,
    int PagePixelWidth,
    int PagePixelHeight);

public sealed record NormalizedBoundingBox(double X, double Y, double Width, double Height);

/// <summary>
/// Axis-aligned bounding box in top-left PDF points (72 pts = 1 inch).
/// </summary>
public sealed record BoundingBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double Area => Width * Height;

    public static Result<BoundingBox> Create(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height))
            return FigureErrors.InvalidBoundingBox("Coordinates must be finite numbers.");

        if (x < 0 || y < 0)
            return FigureErrors.InvalidBoundingBox("Origin coordinates (x, y) must be non-negative.");

        double rx = Math.Round(x, 2), ry = Math.Round(y, 2);
        double rw = Math.Round(width, 2), rh = Math.Round(height, 2);

        if (rw <= 0 || rh <= 0)
            return FigureErrors.InvalidBoundingBox("Width and height must be positive (at least 0.01 pts).");

        return new BoundingBox(rx, ry, rw, rh);
    }

    public Result ValidateWithinPage(double pageWidthPts, double pageHeightPts)
    {
        const double eps = 0.5;
        return X < -eps || Y < -eps || Right > pageWidthPts + eps || Bottom > pageHeightPts + eps
            ? FigureErrors.BoundingBoxOutOfPageBounds(X, Y, Width, Height, pageWidthPts, pageHeightPts)
            : Result.Success();
    }

    public double ComputeIoU(BoundingBox other)
    {
        double inter = ComputeIntersectionArea(other);
        double union = Area + other.Area - inter;
        return union <= 0 ? 0 : inter / union;
    }

    public double ComputeContainment(BoundingBox outer) =>
        Area <= 0 ? 0 : ComputeIntersectionArea(outer) / Area;

    private double ComputeIntersectionArea(BoundingBox other)
    {
        double interW = Math.Max(0, Math.Min(Right, other.Right) - Math.Max(X, other.X));
        double interH = Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y));
        return interW * interH;
    }

    public BoundingBox ClampToPage(
        double pageWidthPts,
        double pageHeightPts,
        double minWidth = 1.0,
        double minHeight = 1.0,
        double marginRight = 2.0,
        double marginBottom = 2.0)
    {
        double x = Math.Clamp(X, 0, Math.Max(0, pageWidthPts - marginRight));
        double y = Math.Clamp(Y, 0, Math.Max(0, pageHeightPts - marginBottom));
        double w = Math.Clamp(Width, minWidth, Math.Max(minWidth, pageWidthPts - x));
        double h = Math.Clamp(Height, minHeight, Math.Max(minHeight, pageHeightPts - y));
        return new BoundingBox(Math.Round(x, 2), Math.Round(y, 2), Math.Round(w, 2), Math.Round(h, 2));
    }

    public NormalizedBoundingBox ToNormalized(double pageWidthPts, double pageHeightPts) =>
        new(
            Math.Clamp(X / pageWidthPts, 0, 1),
            Math.Clamp(Y / pageHeightPts, 0, 1),
            Math.Clamp(Width / pageWidthPts, 0, 1),
            Math.Clamp(Height / pageHeightPts, 0, 1));

    public PixelRect ToPixelRect(int dpi, int paddingPx, double pageWidthPts, double pageHeightPts)
    {
        double scale = dpi / 72.0;
        int pagePxW = Math.Max(1, (int)Math.Ceiling(pageWidthPts * scale));
        int pagePxH = Math.Max(1, (int)Math.Ceiling(pageHeightPts * scale));

        int cx = Math.Clamp((int)Math.Floor(X * scale) - paddingPx, 0, Math.Max(0, pagePxW - 1));
        int cy = Math.Clamp((int)Math.Floor(Y * scale) - paddingPx, 0, Math.Max(0, pagePxH - 1));
        int cr = Math.Clamp((int)Math.Ceiling(Right * scale) + paddingPx, cx + 1, pagePxW);
        int cb = Math.Clamp((int)Math.Ceiling(Bottom * scale) + paddingPx, cy + 1, pagePxH);
        return new PixelRect(cx, cy, Math.Max(1, cr - cx), Math.Max(1, cb - cy), pagePxW, pagePxH);
    }
}
