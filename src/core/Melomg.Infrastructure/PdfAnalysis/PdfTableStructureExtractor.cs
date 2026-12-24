using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Infrastructure.PdfAnalysis;

/// <summary>
/// Reconstructs structured tables (rows and columns) from PDF vector rules and text-span geometry,
/// supporting both gridded/ruled tables and borderless/booktabs tables.
/// </summary>
public sealed class PdfTableStructureExtractor(
    HybridOnnxPdfIngestionEngine pdfEngine) : IPdfTableExtractor
{
    public async Task<Result<ExtractedTable>> ExtractTableAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        string? figureId = null,
        string? caption = null,
        string? tableNumber = null,
        CancellationToken cancellationToken = default)
    {
        var scenesRes = await pdfEngine.GetOrParsePageScenesAsync(pdfPath, [pageNumber], cancellationToken);
        if (!scenesRes.IsSuccess)
            return scenesRes.Error!;

        var scene = scenesRes.Value.Scenes.FirstOrDefault();
        if (scene is null)
            return DocumentErrors.InvalidPageNumber(pageNumber, scenesRes.Value.TotalPages);

        var table = ReconstructFromScene(scene, regionPts, figureId, caption, tableNumber);
        return table;
    }

    internal static ExtractedTable ReconstructFromScene(
        ParsedPageScene scene,
        BoundingBox regionPts,
        string? figureId = null,
        string? caption = null,
        string? tableNumber = null)
    {
        // Keep column-separated cells unmerged by using a tight word gap (5.0 pts)
        var rawInside = scene.TextSpans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .Where(s =>
            {
                double cx = s.X + s.Width * 0.5;
                double cy = s.Y + s.EffectiveHeight * 0.5;
                return cx >= regionPts.X - 3.0 && cx <= regionPts.Right + 3.0 &&
                       cy >= regionPts.Y - 3.0 && cy <= regionPts.Bottom + 3.0;
            })
            .ToList();

        if (rawInside.Count == 0)
            return new ExtractedTable(figureId, scene.PageInfo.PageNumber, regionPts, caption, tableNumber, [], HasHeaderRow: false);

        var cellSpans = PageFigureDetector.MergeTextSpansOnSameLine(rawInside, maxGapPts: 5.5);

        // Extract internal vertical rules from vector shapes to anchor explicit columns
        var vRules = ExtractVerticalRulePositions(scene.VectorShapes, regionPts);
        var hRules = ExtractHorizontalRulePositions(scene.VectorShapes, regionPts);

        // Determine row bands (either via explicit horizontal rules or vertical proximity clustering)
        var rowGroups = GroupIntoRows(cellSpans, hRules);

        // Determine column boundaries (explicit vertical rules if >= 3 lines, else x-gap projection clustering)
        List<(double Left, double Right)> colBounds = vRules.Count >= 3
            ? BuildColumnsFromRules(vRules)
            : BuildColumnsFromTextSpans(cellSpans, regionPts);

        if (colBounds.Count == 0)
            colBounds.Add((regionPts.X, regionPts.Right));

        var rows = new List<IReadOnlyList<string>>(rowGroups.Count);
        bool firstRowBold = false;

        for (int r = 0; r < rowGroups.Count; r++)
        {
            var group = rowGroups[r];
            var cells = new List<string>[colBounds.Count];
            for (int c = 0; c < colBounds.Count; c++)
                cells[c] = [];

            if (r == 0)
                firstRowBold = group.Count > 0 && group.Count(s => s.IsBold) * 2 >= group.Count;

            foreach (var span in group.OrderBy(s => Math.Round(s.Y / 2.5)).ThenBy(s => s.X))
            {
                int colIdx = FindBestColumn(span, colBounds);
                string txt = span.Text.Trim();
                if (!string.IsNullOrEmpty(txt))
                    cells[colIdx].Add(txt);
            }

            var joinedRow = cells.Select(c => string.Join(' ', c).Trim()).ToArray();
            if (joinedRow.Any(s => !string.IsNullOrWhiteSpace(s)))
                rows.Add(joinedRow);
        }

        // Prune completely empty columns
        if (rows.Count > 0)
        {
            int colCount = rows[0].Count;
            var nonEmptyCols = new List<int>(colCount);
            for (int c = 0; c < colCount; c++)
            {
                if (rows.Any(r => c < r.Count && !string.IsNullOrWhiteSpace(r[c])))
                    nonEmptyCols.Add(c);
            }

            if (nonEmptyCols.Count > 0 && nonEmptyCols.Count < colCount)
            {
                rows = rows
                    .Select(r => (IReadOnlyList<string>)nonEmptyCols.Select(c => c < r.Count ? r[c] : string.Empty).ToArray())
                    .ToList();
            }
        }

        bool hasHeader = rows.Count >= 2 && (firstRowBold || hRules.Count >= 2 || rows.Count >= 2);
        return new ExtractedTable(figureId, scene.PageInfo.PageNumber, regionPts, caption, tableNumber, rows, hasHeader);
    }

    private static List<double> ExtractVerticalRulePositions(IReadOnlyList<ParsedVectorShape> shapes, BoundingBox region)
    {
        var xs = new List<double>();
        foreach (var s in shapes)
        {
            if (s.Bounds.Right < region.X - 4 || s.Bounds.X > region.Right + 4 ||
                s.Bounds.Bottom < region.Y - 4 || s.Bounds.Y > region.Bottom + 4)
            {
                continue;
            }

            if (s.IsRectangle && s.Bounds.Width >= 14 && s.Bounds.Height >= 10)
            {
                xs.Add(s.Bounds.X);
                xs.Add(s.Bounds.Right);
            }
            else if (s.Bounds.Width <= 3.0 && s.Bounds.Height >= Math.Max(16.0, region.Height * 0.25))
            {
                xs.Add(s.Bounds.X + s.Bounds.Width * 0.5);
            }
            else if (s.Segments is { Count: > 0 })
            {
                foreach (var seg in s.Segments)
                {
                    if (Math.Abs(seg.X2 - seg.X1) <= 1.5 && Math.Abs(seg.Y2 - seg.Y1) >= 14.0)
                        xs.Add((seg.X1 + seg.X2) * 0.5);
                }
            }
        }

        return DeduplicateSorted(xs, tolerance: 5.0);
    }

    private static List<double> ExtractHorizontalRulePositions(IReadOnlyList<ParsedVectorShape> shapes, BoundingBox region)
    {
        var ys = new List<double>();
        foreach (var s in shapes)
        {
            if (s.Bounds.Right < region.X - 4 || s.Bounds.X > region.Right + 4 ||
                s.Bounds.Bottom < region.Y - 4 || s.Bounds.Y > region.Bottom + 4)
            {
                continue;
            }

            if (s.IsRectangle && s.Bounds.Width >= 20 && s.Bounds.Height >= 8)
            {
                ys.Add(s.Bounds.Y);
                ys.Add(s.Bounds.Bottom);
            }
            else if (s.Bounds.Height <= 3.0 && s.Bounds.Width >= Math.Max(24.0, region.Width * 0.30))
            {
                ys.Add(s.Bounds.Y + s.Bounds.Height * 0.5);
            }
            else if (s.Segments is { Count: > 0 })
            {
                foreach (var seg in s.Segments)
                {
                    if (Math.Abs(seg.Y2 - seg.Y1) <= 1.5 && Math.Abs(seg.X2 - seg.X1) >= 24.0)
                        ys.Add((seg.Y1 + seg.Y2) * 0.5);
                }
            }
        }

        return DeduplicateSorted(ys, tolerance: 4.0);
    }

    private static List<List<ParsedTextSpan>> GroupIntoRows(List<ParsedTextSpan> spans, List<double> hRules)
    {
        var ordered = spans.OrderBy(s => s.Y).ThenBy(s => s.X).ToList();

        // If explicit horizontal rules divide the table into multiple distinct bands, respect them
        if (hRules.Count >= 3)
        {
            var bandBuckets = new List<List<ParsedTextSpan>>();
            for (int b = 0; b < hRules.Count - 1; b++)
            {
                double top = hRules[b] - 2.0;
                double bot = hRules[b + 1] + 2.0;
                var inBand = ordered.Where(s =>
                {
                    double cy = s.Y + s.EffectiveHeight * 0.5;
                    return cy >= top && cy <= bot;
                }).ToList();

                if (inBand.Count > 0)
                {
                    // If a band contains multiple distinct visual lines (e.g. booktabs body between midrule & bottomrule),
                    // subdivide by vertical line spacing
                    var subRows = ClusterByVerticalProximity(inBand);
                    bandBuckets.AddRange(subRows);
                }
            }

            if (bandBuckets.Count >= 2)
                return bandBuckets;
        }

        return ClusterByVerticalProximity(ordered);
    }

    private static List<List<ParsedTextSpan>> ClusterByVerticalProximity(List<ParsedTextSpan> ordered)
    {
        var rows = new List<List<ParsedTextSpan>>();
        foreach (var span in ordered)
        {
            if (rows.Count == 0)
            {
                rows.Add([span]);
                continue;
            }

            var lastRow = rows[^1];
            double anchorY = lastRow.Average(s => s.Y);
            double tol = Math.Max(4.0, Math.Min(lastRow[0].FontSize, span.FontSize) * 0.55);
            if (Math.Abs(span.Y - anchorY) <= tol)
            {
                lastRow.Add(span);
            }
            else
            {
                rows.Add([span]);
            }
        }
        return rows;
    }

    private static List<(double Left, double Right)> BuildColumnsFromRules(List<double> vRules)
    {
        var cols = new List<(double Left, double Right)>(vRules.Count - 1);
        for (int i = 0; i < vRules.Count - 1; i++)
        {
            if (vRules[i + 1] - vRules[i] >= 8.0)
                cols.Add((vRules[i], vRules[i + 1]));
        }
        return cols;
    }

    private static List<(double Left, double Right)> BuildColumnsFromTextSpans(List<ParsedTextSpan> spans, BoundingBox region)
    {
        // Build 1D horizontal occupancy intervals from all spans, then merge overlapping intervals
        var intervals = spans
            .Select(s => (Left: s.X, Right: s.Right))
            .OrderBy(i => i.Left)
            .ThenBy(i => i.Right)
            .ToList();

        if (intervals.Count == 0)
            return [(region.X, region.Right)];

        // Determine a gap tolerance: merge intervals that overlap or are within 4 pts
        var merged = new List<(double Left, double Right)>();
        foreach (var iv in intervals)
        {
            if (merged.Count == 0)
            {
                merged.Add(iv);
                continue;
            }

            var prev = merged[^1];
            if (iv.Left <= prev.Right + 4.0)
            {
                merged[^1] = (prev.Left, Math.Max(prev.Right, iv.Right));
            }
            else
            {
                merged.Add(iv);
            }
        }

        // If header spans merged everything into 1 wide column, fall back to clustering by span start-X
        if (merged.Count == 1 && spans.Count >= 4)
        {
            var startXs = spans.Select(s => s.X).OrderBy(x => x).ToList();
            var clusters = new List<double>();
            foreach (double x in startXs)
            {
                if (clusters.Count == 0 || x - clusters[^1] >= 18.0)
                    clusters.Add(x);
            }

            if (clusters.Count >= 2)
            {
                var inferred = new List<(double Left, double Right)>(clusters.Count);
                for (int i = 0; i < clusters.Count; i++)
                {
                    double left = i == 0 ? region.X : (clusters[i - 1] + clusters[i]) * 0.5;
                    double right = i == clusters.Count - 1 ? region.Right : (clusters[i] + clusters[i + 1]) * 0.5;
                    inferred.Add((left, right));
                }
                return inferred;
            }
        }

        return merged;
    }

    private static int FindBestColumn(ParsedTextSpan span, List<(double Left, double Right)> cols)
    {
        double bestScore = double.NegativeInfinity;
        int bestIdx = 0;
        double cx = span.X + span.Width * 0.5;

        for (int i = 0; i < cols.Count; i++)
        {
            var (left, right) = cols[i];
            double overlap = Math.Min(span.Right, right) - Math.Max(span.X, left);
            if (overlap > 0)
            {
                if (overlap > bestScore)
                {
                    bestScore = overlap;
                    bestIdx = i;
                }
            }
            else if (bestScore <= 0)
            {
                double colMid = (left + right) * 0.5;
                double negDist = -Math.Abs(cx - colMid);
                if (negDist > bestScore)
                {
                    bestScore = negDist;
                    bestIdx = i;
                }
            }
        }

        return bestIdx;
    }

    private static List<double> DeduplicateSorted(List<double> values, double tolerance)
    {
        if (values.Count == 0) return [];
        values.Sort();
        var dedup = new List<double> { values[0] };
        for (int i = 1; i < values.Count; i++)
        {
            if (values[i] - dedup[^1] > tolerance)
                dedup.Add(values[i]);
        }
        return dedup;
    }
}
