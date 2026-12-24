using Melomg.Domain.Documents;

namespace Melomg.Infrastructure.Documents;

/// <summary>
/// Tier-1 deterministic pixel-boundary trimming and Moore-Neighbor / Ramer-Douglas-Peucker
/// foreground contour polygon extractor operating directly on RGB crop buffers.
/// </summary>
internal static class PixelContourExtractor
{
    public static (byte R, byte G, byte B) EstimateBorderBackground(byte[] rgb, int width, int height)
    {
        if (width <= 0 || height <= 0 || rgb.Length < width * height * 3)
            return (255, 255, 255);

        var rSamples = new List<byte>();
        var gSamples = new List<byte>();
        var bSamples = new List<byte>();

        void Sample(int px, int py)
        {
            int idx = (py * width + px) * 3;
            rSamples.Add(rgb[idx]);
            gSamples.Add(rgb[idx + 1]);
            bSamples.Add(rgb[idx + 2]);
        }

        int stepX = Math.Max(1, width / 64);
        int stepY = Math.Max(1, height / 64);

        for (int x = 0; x < width; x += stepX)
        {
            Sample(x, 0);
            if (height > 1) Sample(x, height - 1);
        }
        for (int y = 0; y < height; y += stepY)
        {
            Sample(0, y);
            if (width > 1) Sample(width - 1, y);
        }

        if (rSamples.Count == 0)
            return (255, 255, 255);

        rSamples.Sort();
        gSamples.Sort();
        bSamples.Sort();
        int mid = rSamples.Count / 2;
        return (rSamples[mid], gSamples[mid], bSamples[mid]);
    }

    public static bool IsForegroundPixel(byte r, byte g, byte b, (byte R, byte G, byte B) bg, int tolerance = 22)
    {
        int dr = Math.Abs(r - bg.R);
        int dg = Math.Abs(g - bg.G);
        int db = Math.Abs(b - bg.B);
        return Math.Max(dr, Math.Max(dg, db)) > tolerance;
    }

    public static bool[] ExtractForegroundMask(byte[] rgb, int width, int height, (byte R, byte G, byte B) bg, int tolerance = 22)
    {
        var mask = new bool[width * height];
        for (int y = 0; y < height; y++)
        {
            int rowBase = y * width;
            for (int x = 0; x < width; x++)
            {
                int idx = (rowBase + x) * 3;
                if (IsForegroundPixel(rgb[idx], rgb[idx + 1], rgb[idx + 2], bg, tolerance))
                    mask[rowBase + x] = true;
            }
        }
        return mask;
    }

    public static (int X, int Y, int Width, int Height) ComputeTightPixelBounds(
        byte[] rgb,
        int width,
        int height,
        int tolerance = 22)
    {
        if (width <= 2 || height <= 2 || rgb.Length < width * height * 3)
            return (0, 0, Math.Max(1, width), Math.Max(1, height));

        var bg = EstimateBorderBackground(rgb, width, height);
        int minX = width, minY = height, maxX = -1, maxY = -1;

        for (int y = 0; y < height; y++)
        {
            int rowBase = y * width;
            for (int x = 0; x < width; x++)
            {
                int idx = (rowBase + x) * 3;
                if (IsForegroundPixel(rgb[idx], rgb[idx + 1], rgb[idx + 2], bg, tolerance))
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
            return (0, 0, width, height);

        return (minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    public static byte[] CropRgb(byte[] rgb, int width, int height, int rx, int ry, int rw, int rh)
    {
        int x0 = Math.Clamp(rx, 0, Math.Max(0, width - 1));
        int y0 = Math.Clamp(ry, 0, Math.Max(0, height - 1));
        int cw = Math.Clamp(rw, 1, width - x0);
        int ch = Math.Clamp(rh, 1, height - y0);

        var dst = new byte[cw * ch * 3];
        for (int row = 0; row < ch; row++)
            Buffer.BlockCopy(rgb, ((y0 + row) * width + x0) * 3, dst, row * cw * 3, cw * 3);
        return dst;
    }

    /// <summary>
    /// Tightens a candidate label mask rectangle directly onto contrasting glyph ink pixels
    /// inside the cropped RGB buffer by sampling the immediate perimeter background color.
    /// Opt-in via <c>--tight-label-masks</c>.
    /// </summary>
    public static (int X, int Y, int Width, int Height) SnapMaskRectToInk(
        byte[] rgb,
        int imgW,
        int imgH,
        int rx,
        int ry,
        int rw,
        int rh,
        int marginPx = 0,
        int tolerance = 24)
    {
        if (imgW <= 2 || imgH <= 2 || rw <= 2 || rh <= 2 || rgb.Length < imgW * imgH * 3)
            return (rx, ry, rw, rh);

        int x0 = Math.Clamp(rx, 0, imgW - 1);
        int y0 = Math.Clamp(ry, 0, imgH - 1);
        int x1 = Math.Clamp(rx + rw - 1, x0, imgW - 1);
        int y1 = Math.Clamp(ry + rh - 1, y0, imgH - 1);

        var rSamples = new List<byte>();
        var gSamples = new List<byte>();
        var bSamples = new List<byte>();

        void Sample(int px, int py)
        {
            if (px < 0 || px >= imgW || py < 0 || py >= imgH) return;
            int idx = (py * imgW + px) * 3;
            rSamples.Add(rgb[idx]);
            gSamples.Add(rgb[idx + 1]);
            bSamples.Add(rgb[idx + 2]);
        }

        for (int px = Math.Max(0, x0 - 2); px <= Math.Min(imgW - 1, x1 + 2); px++)
        {
            Sample(px, y0 - 2);
            Sample(px, y0 - 1);
            Sample(px, y1 + 1);
            Sample(px, y1 + 2);
        }
        for (int py = y0; py <= y1; py++)
        {
            Sample(x0 - 2, py);
            Sample(x0 - 1, py);
            Sample(x1 + 1, py);
            Sample(x1 + 2, py);
        }

        (byte R, byte G, byte B) bg = (255, 255, 255);
        if (rSamples.Count > 0)
        {
            rSamples.Sort();
            gSamples.Sort();
            bSamples.Sort();
            int mid = rSamples.Count / 2;
            bg = (rSamples[mid], gSamples[mid], bSamples[mid]);
        }

        int minX = x1 + 1, minY = y1 + 1, maxX = x0 - 1, maxY = y0 - 1;
        int inkPixels = 0;

        for (int py = y0; py <= y1; py++)
        {
            int rowBase = py * imgW;
            for (int px = x0; px <= x1; px++)
            {
                int idx = (rowBase + px) * 3;
                if (IsForegroundPixel(rgb[idx], rgb[idx + 1], rgb[idx + 2], bg, tolerance))
                {
                    if (px < minX) minX = px;
                    if (px > maxX) maxX = px;
                    if (py < minY) minY = py;
                    if (py > maxY) maxY = py;
                    inkPixels++;
                }
            }
        }

        // Only snap if meaningful glyph ink was found inside the region
        if (inkPixels < 3 || maxX < minX || maxY < minY)
            return (rx, ry, rw, rh);

        int pad = Math.Clamp(marginPx, 0, 20);
        int sx0 = Math.Clamp(minX - pad, 0, imgW - 1);
        int sy0 = Math.Clamp(minY - pad, 0, imgH - 1);
        int sx1 = Math.Clamp(maxX + pad + 1, sx0 + 1, imgW);
        int sy1 = Math.Clamp(maxY + pad + 1, sy0 + 1, imgH);
        return (sx0, sy0, Math.Max(1, sx1 - sx0), Math.Max(1, sy1 - sy0));
    }

    /// <summary>
    /// Fits a tight oriented 4-vertex quad (PCA principal-axis bounding box) around a set of 2D pixel points.
    /// Useful for rotated text regions from bitmap probability maps.
    /// </summary>
    public static IReadOnlyList<PdfPoint>? FitOrientedQuad(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 4)
            return null;

        double meanX = 0, meanY = 0;
        foreach (var (x, y) in points) { meanX += x; meanY += y; }
        meanX /= points.Count;
        meanY /= points.Count;

        double sxx = 0, syy = 0, sxy = 0;
        foreach (var (x, y) in points)
        {
            double dx = x - meanX;
            double dy = y - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        double angle = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
        double cos = Math.Cos(angle);
        double sin = Math.Sin(angle);

        double minU = double.MaxValue, maxU = double.MinValue;
        double minV = double.MaxValue, maxV = double.MinValue;
        foreach (var (x, y) in points)
        {
            double dx = x - meanX;
            double dy = y - meanY;
            double u = dx * cos + dy * sin;
            double v = -dx * sin + dy * cos;
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
        }

        PdfPoint ToWorld(double u, double v) =>
            new(Math.Round(meanX + u * cos - v * sin, 2), Math.Round(meanY + u * sin + v * cos, 2));

        return
        [
            ToWorld(minU, minV),
            ToWorld(maxU, minV),
            ToWorld(maxU, maxV),
            ToWorld(minU, maxV)
        ];
    }

    /// <summary>
    /// Extracts a simplified outer contour polygon in pixel coordinates for the foreground mask.
    /// Uses morphological closing (1-pass 3x3 dilation) + Moore-Neighbor tracing + Ramer-Douglas-Peucker simplification.
    /// </summary>
    public static IReadOnlyList<PdfPoint> TraceOuterContour(
        bool[] rawMask,
        int width,
        int height,
        double rdpEpsilon = 2.0,
        int maxVertices = 64)
    {
        if (width < 3 || height < 3 || rawMask.Length < width * height)
            return [];

        // Downsample very large bitmaps for fast, clean contour extraction, then scale back
        int scale = Math.Max(1, Math.Max(width, height) / 512);
        int sw = Math.Max(3, (width + scale - 1) / scale);
        int sh = Math.Max(3, (height + scale - 1) / scale);

        bool[] mask;
        if (scale == 1)
        {
            mask = rawMask;
        }
        else
        {
            mask = new bool[sw * sh];
            for (int y = 0; y < height; y++)
            {
                int sy = y / scale;
                int rowOff = y * width;
                int sRowOff = sy * sw;
                for (int x = 0; x < width; x++)
                {
                    if (rawMask[rowOff + x])
                        mask[sRowOff + (x / scale)] = true;
                }
            }
        }

        // Light 1px dilation to bridge anti-aliased gaps on thin strokes
        var dilated = new bool[sw * sh];
        for (int y = 0; y < sh; y++)
        {
            int rBase = y * sw;
            for (int x = 0; x < sw; x++)
            {
                if (!mask[rBase + x]) continue;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= sh) continue;
                    int nBase = ny * sw;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (nx >= 0 && nx < sw)
                            dilated[nBase + nx] = true;
                    }
                }
            }
        }

        // Find first foreground pixel (top-most, then left-most)
        int startX = -1, startY = -1;
        for (int y = 0; y < sh && startX < 0; y++)
        {
            int rBase = y * sw;
            for (int x = 0; x < sw; x++)
            {
                if (dilated[rBase + x])
                {
                    startX = x;
                    startY = y;
                    break;
                }
            }
        }

        if (startX < 0)
            return [];

        // Moore-Neighbor contour tracing (8-connected clockwise offsets)
        ReadOnlySpan<int> dx8 = [-1, 0, 1, 1, 1, 0, -1, -1];
        ReadOnlySpan<int> dy8 = [-1, -1, -1, 0, 1, 1, 1, 0];

        var boundary = new List<PdfPoint>(256) { new(startX * scale, startY * scale) };
        int cx = startX, cy = startY;
        int backtrackDir = 6; // entered from west (left)
        int maxSteps = sw * sh * 2;

        for (int step = 0; step < maxSteps; step++)
        {
            bool foundNext = false;
            int searchStart = (backtrackDir + 1) & 7;
            for (int k = 0; k < 8; k++)
            {
                int dir = (searchStart + k) & 7;
                int nx = cx + dx8[dir];
                int ny = cy + dy8[dir];
                if (nx >= 0 && nx < sw && ny >= 0 && ny < sh && dilated[ny * sw + nx])
                {
                    // Previous empty neighbor is the new backtrack direction
                    int prevDir = (dir + 7) & 7;
                    int px = cx + dx8[prevDir];
                    int py = cy + dy8[prevDir];
                    // Direction from (nx, ny) pointing back to (px, py)
                    backtrackDir = DirectionBetween(nx, ny, px, py);
                    cx = nx;
                    cy = ny;
                    foundNext = true;
                    break;
                }
            }

            if (!foundNext)
                break;
            if (cx == startX && cy == startY && boundary.Count >= 3)
                break;

            boundary.Add(new PdfPoint(
                Math.Min(width - 1, cx * scale),
                Math.Min(height - 1, cy * scale)));
        }

        if (boundary.Count < 3)
            return [];

        var simplified = SimplifyClosedRdp(boundary, Math.Max(0.5, rdpEpsilon));
        double eps = Math.Max(0.5, rdpEpsilon);
        while (simplified.Count > maxVertices && eps < Math.Max(width, height) * 0.25)
        {
            eps *= 1.5;
            simplified = SimplifyClosedRdp(boundary, eps);
        }

        return simplified.Count >= 3
            ? simplified.Select(p => new PdfPoint(Math.Round(p.X, 2), Math.Round(p.Y, 2))).ToList()
            : [];
    }

    private static int DirectionBetween(int fromX, int fromY, int toX, int toY)
    {
        int dx = Math.Sign(toX - fromX);
        int dy = Math.Sign(toY - fromY);
        return (dx, dy) switch
        {
            (-1, -1) => 0,
            (0, -1) => 1,
            (1, -1) => 2,
            (1, 0) => 3,
            (1, 1) => 4,
            (0, 1) => 5,
            (-1, 1) => 6,
            (-1, 0) => 7,
            _ => 6
        };
    }

    private static List<PdfPoint> SimplifyClosedRdp(List<PdfPoint> pts, double epsilon)
    {
        if (pts.Count <= 4)
            return pts;

        // Split closed loop at the vertex farthest from pts[0] so RDP preserves both ends cleanly
        int farthestIdx = 0;
        double maxDistSq = -1;
        var p0 = pts[0];
        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i].X - p0.X;
            double dy = pts[i].Y - p0.Y;
            double dSq = dx * dx + dy * dy;
            if (dSq > maxDistSq)
            {
                maxDistSq = dSq;
                farthestIdx = i;
            }
        }

        if (farthestIdx <= 0 || farthestIdx >= pts.Count - 1)
            return RdpOpen(pts, epsilon);

        var half1 = pts.GetRange(0, farthestIdx + 1);
        var half2 = new List<PdfPoint>(pts.Count - farthestIdx + 1);
        for (int i = farthestIdx; i < pts.Count; i++) half2.Add(pts[i]);
        half2.Add(pts[0]);

        var s1 = RdpOpen(half1, epsilon);
        var s2 = RdpOpen(half2, epsilon);

        var merged = new List<PdfPoint>(s1.Count + s2.Count);
        merged.AddRange(s1);
        for (int i = 1; i < s2.Count - 1; i++)
            merged.Add(s2[i]);
        return merged;
    }

    private static List<PdfPoint> RdpOpen(List<PdfPoint> pts, double epsilon)
    {
        if (pts.Count <= 2)
            return [.. pts];

        double maxDist = 0;
        int index = 0;
        var start = pts[0];
        var end = pts[^1];

        for (int i = 1; i < pts.Count - 1; i++)
        {
            double d = PerpendicularDistance(pts[i], start, end);
            if (d > maxDist)
            {
                maxDist = d;
                index = i;
            }
        }

        if (maxDist > epsilon)
        {
            var left = RdpOpen(pts.GetRange(0, index + 1), epsilon);
            var right = RdpOpen(pts.GetRange(index, pts.Count - index), epsilon);
            var result = new List<PdfPoint>(left.Count + right.Count - 1);
            result.AddRange(left);
            for (int i = 1; i < right.Count; i++)
                result.Add(right[i]);
            return result;
        }

        return [start, end];
    }

    private static double PerpendicularDistance(PdfPoint pt, PdfPoint lineStart, PdfPoint lineEnd)
    {
        double dx = lineEnd.X - lineStart.X;
        double dy = lineEnd.Y - lineStart.Y;
        double mag = double.Hypot(dx, dy);
        if (mag < 1e-9)
            return double.Hypot(pt.X - lineStart.X, pt.Y - lineStart.Y);
        return Math.Abs(dy * pt.X - dx * pt.Y + lineEnd.X * lineStart.Y - lineEnd.Y * lineStart.X) / mag;
    }
}
