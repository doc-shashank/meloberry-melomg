using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;

namespace Melomg.Infrastructure.PdfAnalysis;

internal static class VisualBoxRefiner
{
    internal static List<BoundingBox> AugmentTensorWithRenderedVisualFeatures(
        float[] tensor,
        int plane,
        int gridWidth,
        int gridHeight,
        RenderedRgbBitmap bitmap,
        IReadOnlyList<ParsedTextSpan> textSpans,
        double pageW,
        double pageH)
    {
        int bmpW = bitmap.Width;
        int bmpH = bitmap.Height;
        var rgb = bitmap.RgbPixels;
        if (bmpW <= 0 || bmpH <= 0 || rgb.Length < bmpW * bmpH * 3)
            return [];

        var inkCell = new float[plane];
        var chromaCell = new float[plane];
        var edgeCell = new float[plane];

        for (int gy = 0; gy < gridHeight; gy++)
        {
            int py0 = (gy * bmpH) / gridHeight;
            int py1 = Math.Max(py0 + 1, ((gy + 1) * bmpH) / gridHeight);

            for (int gx = 0; gx < gridWidth; gx++)
            {
                int px0 = (gx * bmpW) / gridWidth;
                int px1 = Math.Max(px0 + 1, ((gx + 1) * bmpW) / gridWidth);

                int inkCount = 0;
                int chromaCount = 0;
                int edgeCount = 0;
                int samples = 0;

                for (int py = py0; py < py1 && py < bmpH; py++)
                {
                    for (int px = px0; px < px1 && px < bmpW; px++)
                    {
                        int idx = (py * bmpW + px) * 3;
                        byte r = rgb[idx];
                        byte g = rgb[idx + 1];
                        byte b = rgb[idx + 2];

                        int maxC = Math.Max(r, Math.Max(g, b));
                        int minC = Math.Min(r, Math.Min(g, b));
                        int lum = (r * 77 + g * 150 + b * 29) >> 8;

                        if (lum < 240)
                            inkCount++;
                        if (maxC - minC > 22)
                            chromaCount++;

                        if (px + 1 < bmpW && py + 1 < bmpH)
                        {
                            int rIdx = idx + 3;
                            int dIdx = idx + bmpW * 3;
                            int rLum = (rgb[rIdx] * 77 + rgb[rIdx + 1] * 150 + rgb[rIdx + 2] * 29) >> 8;
                            int dLum = (rgb[dIdx] * 77 + rgb[dIdx + 1] * 150 + rgb[dIdx + 2] * 29) >> 8;
                            if (Math.Abs(lum - rLum) + Math.Abs(lum - dLum) > 28)
                                edgeCount++;
                        }
                        samples++;
                    }
                }

                if (samples == 0) continue;
                int cell = gy * gridWidth + gx;
                inkCell[cell] = inkCount / (float)samples;
                chromaCell[cell] = chromaCount / (float)samples;
                edgeCell[cell] = edgeCount / (float)samples;

                // Boost ONNX visual occupancy when colored graphics or high-density non-margin visuals appear
                bool notMargin = gy >= 5 && gy <= gridHeight - 5;
                if (notMargin && (chromaCell[cell] >= 0.04f || (inkCell[cell] >= 0.30f && edgeCell[cell] >= 0.06f)))
                {
                    float visualImgScore = Math.Clamp(chromaCell[cell] * 2.2f + inkCell[cell] * 0.55f, 0f, 1.0f);
                    float visualVecScore = Math.Clamp(edgeCell[cell] * 1.9f, 0f, 0.9f);
                    tensor[cell] = Math.Max(tensor[cell], visualImgScore);
                    tensor[plane + cell] = Math.Max(tensor[plane + cell], visualVecScore);
                }
            }
        }

        // Extract salient graphic components directly from visual bitmap (catches scanned PDFs or Form/shading diagrams)
        var graphicMask = new bool[plane];
        for (int gy = 5; gy < gridHeight - 5; gy++)
        {
            for (int gx = 1; gx < gridWidth - 1; gx++)
            {
                int idx = gy * gridWidth + gx;
                if (chromaCell[idx] >= 0.04f || inkCell[idx] >= 0.42f)
                    graphicMask[idx] = true;
            }
        }

        var visited = new bool[plane];
        var regions = new List<BoundingBox>();
        var queue = new Queue<int>();

        for (int gy = 5; gy < gridHeight - 5; gy++)
        {
            for (int gx = 1; gx < gridWidth - 1; gx++)
            {
                int start = gy * gridWidth + gx;
                if (!graphicMask[start] || visited[start])
                    continue;

                visited[start] = true;
                queue.Enqueue(start);
                int minX = gx, maxX = gx, minY = gy, maxY = gy;
                int count = 0;

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    int cx = cur % gridWidth;
                    int cy = cur / gridWidth;
                    minX = Math.Min(minX, cx);
                    maxX = Math.Max(maxX, cx);
                    minY = Math.Min(minY, cy);
                    maxY = Math.Max(maxY, cy);
                    count++;

                    for (int dy = -2; dy <= 2; dy++)
                    {
                        int ny = cy + dy;
                        if (ny < 5 || ny >= gridHeight - 5) continue;
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int nx = cx + dx;
                            if (nx < 1 || nx >= gridWidth - 1) continue;
                            int nIdx = ny * gridWidth + nx;
                            if (graphicMask[nIdx] && !visited[nIdx])
                            {
                                visited[nIdx] = true;
                                queue.Enqueue(nIdx);
                            }
                        }
                    }
                }

                double bx = (minX / (double)gridWidth) * pageW;
                double by = (minY / (double)gridHeight) * pageH;
                double bw = ((maxX - minX + 1) / (double)gridWidth) * pageW;
                double bh = ((maxY - minY + 1) / (double)gridHeight) * pageH;

                if (count >= 10 && bw >= 65 && bh >= 45 && !(bw > pageW * 0.94 && bh > pageH * 0.94))
                {
                    var candidate = new BoundingBox(Math.Round(bx, 2), Math.Round(by, 2), Math.Round(bw, 2), Math.Round(bh, 2));
                    if (!IsUniformShadedProseBox(candidate, bitmap, textSpans, pageW, pageH))
                        regions.Add(candidate);
                }
            }
        }

        return regions;
    }

    internal static bool IsUniformShadedProseBox(
        BoundingBox box,
        RenderedRgbBitmap bitmap,
        IReadOnlyList<ParsedTextSpan> textSpans,
        double pageW,
        double pageH)
    {
        if (!PageFigureDetector.IsProseCalloutBox(box, textSpans))
            return false;

        double scaleX = bitmap.Width / Math.Max(1.0, pageW);
        double scaleY = bitmap.Height / Math.Max(1.0, pageH);
        int x0 = Math.Clamp((int)Math.Floor((box.X + 4) * scaleX), 0, Math.Max(0, bitmap.Width - 1));
        int x1 = Math.Clamp((int)Math.Ceiling((box.Right - 4) * scaleX), x0, Math.Max(0, bitmap.Width - 1));
        int y0 = Math.Clamp((int)Math.Floor((box.Y + 4) * scaleY), 0, Math.Max(0, bitmap.Height - 1));
        int y1 = Math.Clamp((int)Math.Ceiling((box.Bottom - 4) * scaleY), y0, Math.Max(0, bitmap.Height - 1));

        int bgCount = 0;
        long sumR = 0, sumG = 0, sumB = 0;
        long sumSqR = 0, sumSqG = 0, sumSqB = 0;
        int step = Math.Max(1, Math.Min(x1 - x0, y1 - y0) / 24);

        for (int py = y0; py <= y1; py += step)
        {
            int rowBase = py * bitmap.Width;
            for (int px = x0; px <= x1; px += step)
            {
                int idx = (rowBase + px) * 3;
                byte r = bitmap.RgbPixels[idx];
                byte g = bitmap.RgbPixels[idx + 1];
                byte b = bitmap.RgbPixels[idx + 2];
                int lum = (r * 77 + g * 150 + b * 29) >> 8;
                if (lum < 160) continue; // ignore foreground text ink

                bgCount++;
                sumR += r; sumG += g; sumB += b;
                sumSqR += (long)r * r; sumSqG += (long)g * g; sumSqB += (long)b * b;
            }
        }

        if (bgCount < 16)
            return false;

        double varR = (sumSqR / (double)bgCount) - Math.Pow(sumR / (double)bgCount, 2);
        double varG = (sumSqG / (double)bgCount) - Math.Pow(sumG / (double)bgCount, 2);
        double varB = (sumSqB / (double)bgCount) - Math.Pow(sumB / (double)bgCount, 2);
        double maxStd = Math.Sqrt(Math.Max(0, Math.Max(varR, Math.Max(varG, varB))));
        return maxStd <= 12.0;
    }

    internal static BoundingBox TrimRunningHeaderAndFooter(
        BoundingBox box,
        RenderedRgbBitmap? bmp,
        IReadOnlyList<ParsedTextSpan> textSpans,
        double pageW,
        double pageH)
    {
        double top = box.Y;
        double bottom = box.Bottom;

        bool hasBmp = bmp is not null && bmp.Width > 0 && bmp.Height > 0 &&
                      bmp.RgbPixels.Length >= bmp.Width * bmp.Height * 3;
        double scaleX = hasBmp ? bmp!.Width / Math.Max(1.0, pageW) : 1.0;
        double scaleY = hasBmp ? bmp!.Height / Math.Max(1.0, pageH) : 1.0;
        int px0 = hasBmp ? Math.Clamp((int)Math.Floor((box.X + 2) * scaleX), 0, bmp!.Width - 1) : 0;
        int px1 = hasBmp ? Math.Clamp((int)Math.Ceiling((box.Right - 2) * scaleX), px0, bmp!.Width - 1) : 0;

        bool IsPtRowWhite(int ptY)
        {
            if (!hasBmp) return true;
            int py0 = Math.Clamp((int)Math.Floor(ptY * scaleY), 0, bmp!.Height - 1);
            int py1 = Math.Clamp((int)Math.Floor((ptY + 1) * scaleY) - 1, py0, bmp.Height - 1);
            int ink = 0, total = 0;
            for (int py = py0; py <= py1; py++)
            {
                int rowBase = py * bmp.Width;
                for (int px = px0; px <= px1; px++)
                {
                    int idx = (rowBase + px) * 3;
                    int lum = (bmp.RgbPixels[idx] * 77 + bmp.RgbPixels[idx + 1] * 150 + bmp.RgbPixels[idx + 2] * 29) >> 8;
                    if (lum < 240) ink++;
                    total++;
                }
            }
            return total == 0 || (ink / (double)total) < 0.015;
        }

        // Trim top running header band and bottom running footer band symmetrically
        if (pageH >= 400)
        {
            top = TrimBandEdge(fromTop: true, top, bottom);
            bottom = TrimBandEdge(fromTop: false, top, bottom);
        }

        double TrimBandEdge(bool fromTop, double curTop, double curBottom)
        {
            if (fromTop ? !(curTop < 54 && curBottom > 80) : !(curBottom > pageH - 44 && curTop < pageH - 80))
                return fromTop ? curTop : curBottom;

            var bandSpans = textSpans.Where(s =>
                (fromTop ? s.Y <= 46 && s.Bottom <= 56 : s.Y >= pageH - 44 && s.Bottom <= pageH) &&
                s.FontSize <= 14 && !CaptionAnchorMatcher.IsCaptionText(s.Text) &&
                s.Right >= box.X - 10 && s.X <= box.Right + 10).ToList();
            bool hasBandSpan = bandSpans.Count > 0;
            if (!hasBandSpan && (fromTop ? curTop > 34 : curBottom < pageH - 28))
                return fromTop ? curTop : curBottom;

            bool trimmedWithBitmap = false;
            double result = fromTop ? curTop : curBottom;
            if (hasBmp)
            {
                int dir = fromTop ? 1 : -1;
                int yStart = fromTop ? (int)Math.Floor(Math.Max(curTop + 2, 16)) : (int)Math.Ceiling(Math.Min(curBottom - 2, pageH - 16));
                int yEnd = fromTop ? (int)Math.Ceiling(Math.Min(78.0, curBottom - 24.0)) : (int)Math.Floor(Math.Max(pageH - 72, curTop + 24));
                if ((yEnd - yStart) * dir > 8)
                {
                    bool seenBandInk = false;
                    int gapStart = -1, selectedGap = -1;
                    for (int ptY = yStart; dir > 0 ? ptY <= yEnd : ptY >= yEnd; ptY += dir)
                    {
                        if (!IsPtRowWhite(ptY))
                        {
                            bool inBandGap = fromTop ? (gapStart >= 0 && ptY - gapStart >= 5 && gapStart <= 58)
                                                     : (gapStart >= 0 && gapStart - ptY >= 5 && gapStart >= pageH - 58);
                            if (inBandGap)
                            {
                                int inkRowsPast = 0;
                                int checkLimit = fromTop
                                    ? (int)Math.Ceiling(Math.Min(curBottom - 2, ptY + 12))
                                    : (int)Math.Floor(Math.Max(curTop + 2, ptY - 12));
                                for (int cy = ptY; dir > 0 ? cy <= checkLimit : cy >= checkLimit; cy += dir)
                                    if (!IsPtRowWhite(cy)) inkRowsPast++;

                                if (inkRowsPast >= 3 || (fromTop ? ptY >= 46 : ptY <= pageH - 46))
                                {
                                    selectedGap = ptY;
                                    break;
                                }
                            }
                            gapStart = -1;
                            if (fromTop ? ptY <= 48 : ptY >= pageH - 46) seenBandInk = true;
                        }
                        else if (seenBandInk && gapStart < 0)
                        {
                            gapStart = ptY;
                        }
                    }

                    if (fromTop && selectedGap < 0 && gapStart >= 0 && (yEnd + 1) - gapStart >= 5 && gapStart <= 58)
                        selectedGap = yEnd + 1;
                    else if (!fromTop && selectedGap < 0 && gapStart >= 0 && gapStart - (yEnd - 1) >= 5 && gapStart >= pageH - 58)
                        selectedGap = yEnd - 1;

                    if (selectedGap > 0)
                    {
                        if (fromTop)
                        {
                            int checkBelowEnd = (int)Math.Ceiling(Math.Min(curBottom - 2, selectedGap + 60));
                            int firstInkY = -1;
                            for (int ptY = selectedGap; ptY <= checkBelowEnd; ptY++)
                                if (!IsPtRowWhite(ptY)) { firstInkY = ptY; break; }
                            if (firstInkY >= 0)
                            {
                                double candidate = Math.Max(selectedGap - 1.0, firstInkY - 1.5);
                                if (candidate < curBottom - 20) { result = Math.Max(curTop, candidate); trimmedWithBitmap = true; }
                            }
                        }
                        else
                        {
                            int checkAboveEnd = (int)Math.Floor(Math.Max(curTop + 2, selectedGap - 60));
                            int firstInkY = -1;
                            for (int ptY = selectedGap; ptY >= checkAboveEnd; ptY--)
                                if (!IsPtRowWhite(ptY)) { firstInkY = ptY; break; }
                            if (firstInkY >= 0)
                            {
                                double candidate = Math.Min(selectedGap + 1.0, firstInkY + 1.5);
                                if (candidate > curTop + 20) { result = Math.Min(curBottom, candidate); trimmedWithBitmap = true; }
                            }
                        }
                    }
                }
            }

            if (!trimmedWithBitmap && hasBandSpan)
            {
                if (fromTop)
                {
                    double maxHdrBottom = bandSpans.Max(s => s.Bottom);
                    if (maxHdrBottom + 4 < curBottom - 20) result = Math.Max(curTop, maxHdrBottom + 2.0);
                }
                else
                {
                    double minFtrTop = bandSpans.Min(s => s.Y);
                    if (minFtrTop - 4 > curTop + 20) result = Math.Min(curBottom, minFtrTop - 2.0);
                }
            }

            return result;
        }

        return new BoundingBox(box.X, top, box.Width, Math.Max(4, bottom - top)).ClampToPage(pageW, pageH);
    }

    internal static BoundingBox ExpandBoxWithAttachedLabels(
        BoundingBox artworkBox,
        IReadOnlyList<ParsedTextSpan> fineTextSpans,
        BoundingBox? captionBox,
        double pageW,
        double pageH)
    {
        double left = artworkBox.X;
        double top = artworkBox.Y;
        double right = artworkBox.Right;
        double bottom = artworkBox.Bottom;

        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var span in fineTextSpans)
            {
                var t = span.Text.Trim();
                if (t.Length == 0 || t.Length > 48 || CaptionAnchorMatcher.IsCaptionText(t))
                    continue;

                if (span.Y <= 50 || span.Bottom >= pageH - 42)
                    continue;

                if (span.Width > Math.Max(artworkBox.Width * 0.72, 165))
                    continue;

                var spanBox = new BoundingBox(span.X, span.Y, Math.Max(2, span.Width), span.EffectiveHeight);
                if (captionBox is not null && spanBox.ComputeContainment(ExpandRect(captionBox, 3)) > 0.35)
                    continue;

                if (span.X >= left - 18 && span.Right <= right + 18 &&
                    span.Y >= top - 16 && span.Bottom <= bottom + 16)
                {
                    // Do not cross top or bottom caption barriers (avoids horizontal bleed from caption-band spans)
                    if (captionBox is not null && captionBox.Bottom <= artworkBox.Y + 4 && span.Y < captionBox.Bottom + 2)
                        continue;
                    if (captionBox is not null && captionBox.Y >= artworkBox.Bottom - 4 && span.Bottom > captionBox.Y - 2)
                        continue;

                    left = Math.Min(left, span.X);
                    top = Math.Min(top, span.Y);
                    right = Math.Max(right, span.Right);
                    bottom = Math.Max(bottom, span.Bottom);
                }
            }
        }

        return new BoundingBox(left, top, Math.Max(4, right - left), Math.Max(4, bottom - top)).ClampToPage(pageW, pageH);
    }

    internal static BoundingBox SnapBoxEdgesToVisualInk(
        BoundingBox box,
        RenderedRgbBitmap bmp,
        BoundingBox? captionBox,
        double pageW,
        double pageH)
    {
        var rgb = bmp.RgbPixels;
        if (bmp.Width <= 0 || bmp.Height <= 0 || rgb.Length < bmp.Width * bmp.Height * 3)
            return box;

        double scaleX = bmp.Width / Math.Max(1.0, pageW);
        double scaleY = bmp.Height / Math.Max(1.0, pageH);

        double left = box.X;
        double top = box.Y;
        double right = box.Right;
        double bottom = box.Bottom;

        // Estimate local background RGB from the bitmap perimeter (handles off-white/tinted pages)
        var bg = Melomg.Infrastructure.Extraction.PixelContourExtractor.EstimateBorderBackground(rgb, bmp.Width, bmp.Height);

        double EdgeInkRatioVertical(double ptX, double ptTop, double ptBottom)
        {
            int px = Math.Clamp((int)Math.Round(ptX * scaleX), 0, bmp.Width - 1);
            int y0 = Math.Clamp((int)Math.Floor(ptTop * scaleY), 0, bmp.Height - 1);
            int y1 = Math.Clamp((int)Math.Ceiling(ptBottom * scaleY), y0, bmp.Height - 1);
            int ink = 0, total = Math.Max(1, y1 - y0 + 1);
            for (int py = y0; py <= y1; py++)
            {
                int idx = (py * bmp.Width + px) * 3;
                if (Melomg.Infrastructure.Extraction.PixelContourExtractor.IsForegroundPixel(rgb[idx], rgb[idx + 1], rgb[idx + 2], bg, 22))
                    ink++;
            }
            return ink / (double)total;
        }

        double EdgeInkRatioHorizontal(double ptY, double ptLeft, double ptRight)
        {
            int py = Math.Clamp((int)Math.Round(ptY * scaleY), 0, bmp.Height - 1);
            int x0 = Math.Clamp((int)Math.Floor(ptLeft * scaleX), 0, bmp.Width - 1);
            int x1 = Math.Clamp((int)Math.Ceiling(ptRight * scaleX), x0, bmp.Width - 1);
            int ink = 0, total = Math.Max(1, x1 - x0 + 1);
            for (int px = x0; px <= x1; px++)
            {
                int idx = (py * bmp.Width + px) * 3;
                if (Melomg.Infrastructure.Extraction.PixelContourExtractor.IsForegroundPixel(rgb[idx], rgb[idx + 1], rgb[idx + 2], bg, 22))
                    ink++;
            }
            return ink / (double)total;
        }

        bool HasEdgeInkVertical(double ptX, double ptTop, double ptBottom) => EdgeInkRatioVertical(ptX, ptTop, ptBottom) >= 0.03;
        bool HasEdgeInkHorizontal(double ptY, double ptLeft, double ptRight) => EdgeInkRatioHorizontal(ptY, ptLeft, ptRight) >= 0.03;

        // 1. Outward expansion pass (up to 18 pts, bounded by header/footer and caption barriers)
        for (int step = 0; step < 18; step++)
        {
            if (left >= 1.5 && HasEdgeInkVertical(left, top, bottom)) left -= 1.0;
            else break;
        }

        for (int step = 0; step < 18; step++)
        {
            if (right <= pageW - 1.5 && HasEdgeInkVertical(right, top, bottom)) right += 1.0;
            else break;
        }

        for (int step = 0; step < 18; step++)
        {
            bool entersHeader = box.Y >= 46 && top - 1.0 < 46;
            bool capAbove = captionBox is not null && captionBox.Bottom <= box.Y + 4 && top - 1.0 <= captionBox.Bottom + 2.5;
            if (!entersHeader && !capAbove && top >= 1.5 && HasEdgeInkHorizontal(top, left, right)) top -= 1.0;
            else break;
        }

        for (int step = 0; step < 18; step++)
        {
            bool capBelow = captionBox is not null && captionBox.Y >= box.Bottom - 4 && bottom + 1.0 >= captionBox.Y - 2.5;
            if (!capBelow && bottom <= pageH - 1.5 && HasEdgeInkHorizontal(bottom, left, right)) bottom += 1.0;
            else break;
        }

        // 2. Inward whitespace trim pass (tightens loose YOLO boxes while preserving a 1pt margin and >= 20pt min size)
        const double trimThreshold = 0.005;
        const double minTrimDim = 20.0;
        double maxTrimX = Math.Min(48.0, (right - left - minTrimDim) * 0.45);
        double maxTrimY = Math.Min(48.0, (bottom - top - minTrimDim) * 0.45);

        if (maxTrimX > 2.0)
        {
            double trimmed = 0;
            while (trimmed < maxTrimX && right - left > minTrimDim && EdgeInkRatioVertical(left, top, bottom) < trimThreshold)
            { left += 1.0; trimmed += 1.0; }
            if (trimmed > 1.0) left = Math.Max(box.X, left - 1.0);

            trimmed = 0;
            while (trimmed < maxTrimX && right - left > minTrimDim && EdgeInkRatioVertical(right, top, bottom) < trimThreshold)
            { right -= 1.0; trimmed += 1.0; }
            if (trimmed > 1.0) right = Math.Min(pageW, right + 1.0);
        }

        if (maxTrimY > 2.0)
        {
            double trimmed = 0;
            while (trimmed < maxTrimY && bottom - top > minTrimDim && EdgeInkRatioHorizontal(top, left, right) < trimThreshold)
            { top += 1.0; trimmed += 1.0; }
            if (trimmed > 1.0) top = Math.Max(box.Y, top - 1.0);

            trimmed = 0;
            while (trimmed < maxTrimY && bottom - top > minTrimDim && EdgeInkRatioHorizontal(bottom, left, right) < trimThreshold)
            { bottom -= 1.0; trimmed += 1.0; }
            if (trimmed > 1.0) bottom = Math.Min(pageH, bottom + 1.0);
        }

        return new BoundingBox(left, top, Math.Max(4, right - left), Math.Max(4, bottom - top)).ClampToPage(pageW, pageH);
    }

    internal static BoundingBox ExpandRect(BoundingBox box, double pad) =>
        new(Math.Max(0, box.X - pad), Math.Max(0, box.Y - pad), box.Width + 2 * pad, box.Height + 2 * pad);
}
