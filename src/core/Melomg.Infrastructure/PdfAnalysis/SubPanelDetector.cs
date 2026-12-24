using System.Text.RegularExpressions;
using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;
using Melomg.Infrastructure.Documents;

namespace Melomg.Infrastructure.PdfAnalysis;

/// <summary>
/// Detects individual sub-panels (e.g. (a), (b), (c) or A, B, C) inside a composite multi-panel figure
/// using panel label anchors and/or blank whitespace gutter projection on the rendered region.
/// </summary>
public sealed partial class SubPanelDetector(
    HybridOnnxPdfIngestionEngine pdfEngine) : ISubPanelDetector
{
    public async Task<Result<IReadOnlyList<DetectedSubPanel>>> DetectSubPanelsAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        RenderedRgbBitmap? renderedRegion = null,
        CancellationToken cancellationToken = default)
    {
        var scenesRes = await pdfEngine.GetOrParsePageScenesAsync(pdfPath, [pageNumber], cancellationToken);
        if (!scenesRes.IsSuccess)
            return scenesRes.Error!;

        var scene = scenesRes.Value.Scenes.FirstOrDefault();
        if (scene is null)
            return DocumentErrors.InvalidPageNumber(pageNumber, scenesRes.Value.TotalPages);

        var panels = DetectFromSceneAndBitmap(scene, regionPts, renderedRegion);
        return Result<IReadOnlyList<DetectedSubPanel>>.Success(panels);
    }

    internal static IReadOnlyList<DetectedSubPanel> DetectFromSceneAndBitmap(
        ParsedPageScene scene,
        BoundingBox regionPts,
        RenderedRgbBitmap? renderedRegion)
    {
        // 1. Look for explicit sub-panel labels inside or immediately bordering the figure: (a)/(b)/(c), a)/b), A/B/C
        var markers = new List<(string Label, double X, double Y, double Right, double Bottom)>();
        var mergedSpans = PageFigureDetector.MergeTextSpansOnSameLine(scene.TextSpans, maxGapPts: 6.0);

        foreach (var span in mergedSpans)
        {
            double cx = span.X + span.Width * 0.5;
            double cy = span.Y + span.EffectiveHeight * 0.5;
            if (cx < regionPts.X - 6 || cx > regionPts.Right + 6 ||
                cy < regionPts.Y - 6 || cy > regionPts.Bottom + 14)
            {
                continue;
            }

            string trimmed = span.Text.Trim();
            var m = PanelMarkerRegex().Match(trimmed);
            if (!m.Success)
                continue;

            string letter = m.Groups["ch"].Value.ToLowerInvariant();
            if (markers.Any(x => x.Label == letter))
                continue;

            markers.Add((letter, span.X, span.Y, span.Right, span.Bottom));
        }

        // Validate we have at least 2 sequential-looking panel markers starting near 'a'
        if (markers.Count >= 2 && markers.Any(m => m.Label == "a") && markers.Any(m => m.Label == "b"))
        {
            var ordered = markers.OrderBy(m => m.Label, StringComparer.Ordinal).ToList();
            return PartitionByMarkers(ordered, regionPts);
        }

        // 2. Fallback: split by prominent blank vertical or horizontal gutters in the rendered bitmap
        if (renderedRegion is not null && renderedRegion.Width >= 80 && renderedRegion.Height >= 60)
        {
            var gutterBoxes = PartitionByWhitespaceGutters(renderedRegion, regionPts);
            if (gutterBoxes.Count >= 2)
                return gutterBoxes;
        }

        return [];
    }

    private static List<DetectedSubPanel> PartitionByMarkers(
        List<(string Label, double X, double Y, double Right, double Bottom)> markers,
        BoundingBox region)
    {
        // Group markers into rows by Y proximity (within 30% of region height)
        double rowTol = Math.Max(24.0, region.Height * 0.28);
        var byY = markers.OrderBy(m => m.Y).ThenBy(m => m.X).ToList();
        var markerRows = new List<List<(string Label, double X, double Y, double Right, double Bottom)>>();

        foreach (var mk in byY)
        {
            if (markerRows.Count == 0 || Math.Abs(mk.Y - markerRows[^1][0].Y) > rowTol)
                markerRows.Add([mk]);
            else
                markerRows[^1].Add(mk);
        }

        var panels = new List<DetectedSubPanel>(markers.Count);
        int rowCount = markerRows.Count;
        var rowYBounds = new List<(double Top, double Bottom)>(rowCount);

        for (int r = 0; r < rowCount; r++)
        {
            double avgY = markerRows[r].Average(m => m.Y);
            bool markersAtBottom = avgY > region.Y + region.Height * 0.65 && rowCount == 1;
            double top = r == 0
                ? region.Y
                : (markersAtBottom ? region.Y : (markerRows[r - 1].Average(m => m.Y) + avgY) * 0.5);
            double bottom = r == rowCount - 1
                ? region.Bottom
                : (avgY + markerRows[r + 1].Average(m => m.Y)) * 0.5;
            rowYBounds.Add((top, bottom));
        }

        for (int r = 0; r < rowCount; r++)
        {
            var row = markerRows[r].OrderBy(m => m.X).ToList();
            var (top, bottom) = rowYBounds[r];
            for (int c = 0; c < row.Count; c++)
            {
                double left = c == 0 ? region.X : (row[c - 1].X + row[c].X) * 0.5;
                double right = c == row.Count - 1 ? region.Right : (row[c].X + row[c + 1].X) * 0.5;

                // If markers sit on the left edge of each subpanel, split directly at the next marker's X - 4
                if (c > 0 && row[c].X > row[c - 1].Right + 16)
                    left = Math.Max(region.X, row[c].X - 4.0);
                if (c < row.Count - 1 && row[c + 1].X > row[c].Right + 16)
                    right = Math.Min(region.Right, row[c + 1].X - 4.0);

                double pw = Math.Max(8.0, right - left);
                double ph = Math.Max(8.0, bottom - top);
                panels.Add(new DetectedSubPanel(
                    row[c].Label,
                    new BoundingBox(Math.Round(left, 2), Math.Round(top, 2), Math.Round(pw, 2), Math.Round(ph, 2)),
                    Confidence: 0.90));
            }
        }

        return panels.OrderBy(p => p.PanelLabel, StringComparer.Ordinal).ToList();
    }

    private static List<DetectedSubPanel> PartitionByWhitespaceGutters(RenderedRgbBitmap bmp, BoundingBox region)
    {
        var bg = PixelContourExtractor.EstimateBorderBackground(bmp.RgbPixels, bmp.Width, bmp.Height);
        var fg = PixelContourExtractor.ExtractForegroundMask(bmp.RgbPixels, bmp.Width, bmp.Height, bg);

        // Find widest clear vertical gutter in the middle 70% of width
        var vSplits = FindGutterSplitCenters(fg, bmp.Width, bmp.Height, vertical: true);
        if (vSplits.Count is >= 1 and <= 3)
        {
            return BuildLinearPanels(vSplits, bmp.Width, region, vertical: true);
        }

        var hSplits = FindGutterSplitCenters(fg, bmp.Width, bmp.Height, vertical: false);
        if (hSplits.Count is >= 1 and <= 3)
        {
            return BuildLinearPanels(hSplits, bmp.Height, region, vertical: false);
        }

        return [];
    }

    private static List<int> FindGutterSplitCenters(bool[] fg, int w, int h, bool vertical)
    {
        int axisLen = vertical ? w : h;
        int crossLen = vertical ? h : w;
        int margin = Math.Max(12, axisLen / 6);
        int minGutter = Math.Max(8, axisLen / 28);

        var splits = new List<int>();
        int runStart = -1;

        for (int a = margin; a < axisLen - margin; a++)
        {
            int fgCount = 0;
            for (int c = 0; c < crossLen; c++)
            {
                int idx = vertical ? (c * w + a) : (a * w + c);
                if (fg[idx]) fgCount++;
            }

            bool isBlank = fgCount <= Math.Max(1, crossLen / 200);
            if (isBlank)
            {
                if (runStart < 0) runStart = a;
            }
            else if (runStart >= 0)
            {
                int runLen = a - runStart;
                if (runLen >= minGutter)
                    splits.Add((runStart + a) / 2);
                runStart = -1;
            }
        }

        if (runStart >= 0 && (axisLen - margin - runStart) >= minGutter)
            splits.Add((runStart + axisLen - margin) / 2);

        return splits;
    }

    private static List<DetectedSubPanel> BuildLinearPanels(List<int> splitPx, int axisPx, BoundingBox region, bool vertical)
    {
        var cuts = new List<double> { 0.0 };
        foreach (int px in splitPx)
            cuts.Add(px / (double)Math.Max(1, axisPx));
        cuts.Add(1.0);

        var result = new List<DetectedSubPanel>(cuts.Count - 1);
        for (int i = 0; i < cuts.Count - 1; i++)
        {
            char label = (char)('a' + i);
            BoundingBox box = vertical
                ? new BoundingBox(
                    Math.Round(region.X + cuts[i] * region.Width, 2),
                    region.Y,
                    Math.Round(Math.Max(8.0, (cuts[i + 1] - cuts[i]) * region.Width), 2),
                    region.Height)
                : new BoundingBox(
                    region.X,
                    Math.Round(region.Y + cuts[i] * region.Height, 2),
                    region.Width,
                    Math.Round(Math.Max(8.0, (cuts[i + 1] - cuts[i]) * region.Height), 2));

            result.Add(new DetectedSubPanel(label.ToString(), box, Confidence: 0.78));
        }

        return result;
    }

    [GeneratedRegex(@"^(?:\((?<ch>[a-hA-H])\)|(?<ch>[a-hA-H])[.)]|(?<ch>[A-H]))$", RegexOptions.Compiled)]
    private static partial Regex PanelMarkerRegex();
}
