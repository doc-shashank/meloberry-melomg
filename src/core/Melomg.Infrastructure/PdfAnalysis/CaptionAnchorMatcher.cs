using System.Text;
using Melomg.Domain.Documents;

namespace Melomg.Infrastructure.PdfAnalysis;

internal static class CaptionAnchorMatcher
{
    internal static List<PageCaptionAnchor> ExtractPageCaptionAnchors(
        IReadOnlyList<ParsedTextSpan> textSpans,
        double pageW,
        double pageH)
    {
        var anchors = new List<PageCaptionAnchor>();

        var visualLines = MergeSameBaselineSpans(textSpans, pageW);

        for (int i = 0; i < visualLines.Count; i++)
        {
            var lead = visualLines[i];
            if (!FigureNumberNormalizer.TryParseFigureCaption(lead.Text, out var initialParsed))
                continue;

            // Reject wrapped inline prose references whose immediately preceding line is an unfinished prose line in the same column
            bool bareNumberLine = string.Equals(lead.Text.Trim(), initialParsed.ShortLabel, StringComparison.OrdinalIgnoreCase);
            if (bareNumberLine && HasUnfinishedPrecedingProseLine(lead, visualLines))
                continue;

            var lines = new List<ParsedTextSpan> { lead };
            var sb = new StringBuilder(lead.Text.Trim());

            bool hasRightColumnNeighbor = visualLines.Any(s =>
                !ReferenceEquals(s, lead) &&
                s.X > pageW * 0.48 &&
                Math.Abs(s.Y - lead.Y) <= 45);
            bool inLeftColumn = !bareNumberLine && lead.Right < pageW * 0.52 && (lead.Width >= pageW * 0.25 || hasRightColumnNeighbor);
            bool inRightColumn = lead.X > pageW * 0.48;
            double maxVerticalGap = Math.Max(lead.FontSize * 1.45, 11.0);

            var prevLine = lead;
            for (int k = 0; k < 64; k++)
            {
                ParsedTextSpan? nextLine = null;
                double minGap = double.MaxValue;

                foreach (var cand in visualLines)
                {
                    if (ReferenceEquals(cand, prevLine) || lines.Contains(cand))
                        continue;
                    if (IsCaptionText(cand.Text) || FigureNumberNormalizer.IsNonFigureArtifactCaption(cand.Text))
                        continue;
                    if (cand.FontSize > lead.FontSize + 0.8)
                        continue;

                    if (lead.Width >= 80 && cand.X > lead.Right - 4)
                        continue;
                    if (inLeftColumn && (cand.X > pageW * 0.48 || cand.Right > pageW * 0.52))
                        continue;
                    if (inRightColumn && cand.X < pageW * 0.48)
                        continue;
                    if ((inLeftColumn || inRightColumn) && cand.X > prevLine.Right + 24)
                        continue;

                    double verticalGap = cand.Y - prevLine.Bottom;
                    if (verticalGap < -2 || verticalGap > maxVerticalGap)
                        continue;

                    bool alignedWithLead = Math.Abs(cand.X - lead.X) <= 18;
                    bool alignedWithPrev = Math.Abs(cand.X - prevLine.X) <= 18;
                    bool hangingIndent = cand.X >= lead.X - 18 && cand.X <= lead.Right + 24;
                    if (!alignedWithLead && !alignedWithPrev && !hangingIndent)
                        continue;

                    if (verticalGap < minGap)
                    {
                        minGap = verticalGap;
                        nextLine = cand;
                    }
                }

                if (nextLine is null)
                    break;

                lines.Add(nextLine);
                sb.Append(' ').Append(nextLine.Text.Trim());
                prevLine = nextLine;
            }

            string mergedText = sb.ToString().Trim();
            if (!FigureNumberNormalizer.TryParseFigureCaption(mergedText, out var finalParsed))
                continue;

            double minX = lines.Min(l => l.X);
            double minY = lines.Min(l => l.Y);
            double maxX = lines.Max(l => l.Right);
            double maxY = lines.Max(l => l.Bottom);
            var capBox = new BoundingBox(minX, minY, Math.Max(4, maxX - minX), Math.Max(6, maxY - minY)).ClampToPage(pageW, pageH);
            anchors.Add(new PageCaptionAnchor(mergedText, capBox, finalParsed));
        }

        return anchors;
    }

    private static List<ParsedTextSpan> MergeSameBaselineSpans(IReadOnlyList<ParsedTextSpan> spans, double pageW)
    {
        if (spans.Count <= 1)
            return [.. spans];

        var ordered = spans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .OrderBy(s => s.Y)
            .ThenBy(s => s.X)
            .ToList();

        var merged = new List<ParsedTextSpan>(ordered.Count);
        foreach (var span in ordered)
        {
            bool combined = false;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                var prev = merged[i];
                double yTol = Math.Max(2.5, Math.Max(prev.FontSize, span.FontSize) * 0.35);
                if (Math.Abs(span.Y - prev.Y) > yTol)
                {
                    if (span.Y - prev.Y > 24) break;
                    continue;
                }

                double hGap = span.X - prev.Right;
                bool crossesColumns = prev.Right < pageW * 0.48 && span.X > pageW * 0.50;
                if (crossesColumns || hGap < -6 || hGap > Math.Max(28, prev.FontSize * 2.5))
                    continue;

                double minX = Math.Min(prev.X, span.X);
                double minY = Math.Min(prev.Y, span.Y);
                double maxX = Math.Max(prev.Right, span.Right);
                double maxY = Math.Max(prev.Bottom, span.Bottom);
                string joiner = hGap <= 1.2 && (prev.Text.EndsWith('-') || span.Text.StartsWith(',') || span.Text.StartsWith('.')) ? "" : " ";
                merged[i] = new ParsedTextSpan(
                    minX,
                    minY,
                    Math.Max(1, maxX - minX),
                    Math.Max(prev.FontSize, span.FontSize),
                    string.Concat(prev.Text.TrimEnd(), joiner, span.Text.TrimStart()),
                    Math.Max(1, maxY - minY),
                    Quad: null,
                    FontName: prev.FontName ?? span.FontName,
                    IsBold: prev.IsBold || span.IsBold,
                    IsItalic: prev.IsItalic && span.IsItalic);
                combined = true;
                break;
            }

            if (!combined)
                merged.Add(span);
        }

        return merged;
    }

    private static bool HasUnfinishedPrecedingProseLine(ParsedTextSpan lead, IReadOnlyList<ParsedTextSpan> textSpans)
    {
        foreach (var prev in textSpans)
        {
            if (ReferenceEquals(prev, lead)) continue;
            double vGap = lead.Y - prev.Bottom;
            if (vGap < -2 || vGap > Math.Max(lead.FontSize * 0.65, 8.0)) continue;
            if (Math.Abs(prev.X - lead.X) > 10.0 || Math.Abs(prev.FontSize - lead.FontSize) > 0.7) continue;
            string t = prev.Text.Trim();
            if (t.Length < 25) continue;
            char last = t[^1];
            if (last is not ('.' or ':' or '?' or '!'))
                return true;
        }
        return false;
    }

    internal static List<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source, PageCaptionAnchor? Anchor)>
        AssignCaptionsToPageFigures(
            IReadOnlyList<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source)> trimmedRegions,
            IReadOnlyList<ParsedTextSpan> textSpans,
            double pageW,
            double pageH,
            string? dominantVocabPrefix = null,
            IReadOnlyList<PageCaptionAnchor>? precomputedAnchors = null)
    {
        var regions = trimmedRegions.ToList();
        var anchors = precomputedAnchors ?? ExtractPageCaptionAnchors(textSpans, pageW, pageH);

        // Multi-panel fusion: if two adjacent figures sit side-by-side under a single spanning caption, fuse them once
        if (regions.Count >= 2 && anchors.Count > 0 && anchors.Count < regions.Count)
        {
            var mergedIndices = new HashSet<int>();
            var fusedList = new List<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source)>();

            for (int cIdx = 0; cIdx < anchors.Count; cIdx++)
            {
                var cap = anchors[cIdx];
                var spanningMembers = new List<int>();
                for (int rIdx = 0; rIdx < regions.Count; rIdx++)
                {
                    if (mergedIndices.Contains(rIdx)) continue;
                    var box = regions[rIdx].Box;
                    double dyBelow = cap.Box.Y - box.Bottom;
                    double hOverlap = Math.Min(box.Right, cap.Box.Right) - Math.Max(box.X, cap.Box.X);
                    if (dyBelow >= -24 && dyBelow <= 85 && hOverlap >= 16)
                        spanningMembers.Add(rIdx);
                }

                if (spanningMembers.Count == 2)
                {
                    var b0 = regions[spanningMembers[0]];
                    var b1 = regions[spanningMembers[1]];
                    double hGap = Math.Max(0, Math.Max(b0.Box.X, b1.Box.X) - Math.Min(b0.Box.Right, b1.Box.Right));
                    double vOverlap = Math.Min(b0.Box.Bottom, b1.Box.Bottom) - Math.Max(b0.Box.Y, b1.Box.Y);
                    double minX = Math.Min(b0.Box.X, b1.Box.X);
                    double minY = Math.Min(b0.Box.Y, b1.Box.Y);
                    double maxX = Math.Max(b0.Box.Right, b1.Box.Right);
                    double maxY = Math.Max(b0.Box.Bottom, b1.Box.Bottom);
                    double unionW = maxX - minX;
                    double unionH = maxY - minY;

                    bool neitherHasCloserOwnCap = !anchors.Where((_, idx) => idx != cIdx).Any(other =>
                        TryScoreCaptionMatch(b0.Box, other, dominantVocabPrefix, out _) ||
                        TryScoreCaptionMatch(b1.Box, other, dominantVocabPrefix, out _));

                    if (neitherHasCloserOwnCap && hGap <= 42 && vOverlap >= 24 &&
                        unionW <= pageW * 0.94 && unionH <= pageH * 0.88)
                    {
                        mergedIndices.Add(spanningMembers[0]);
                        mergedIndices.Add(spanningMembers[1]);
                        fusedList.Add((
                            new BoundingBox(minX, minY, unionW, unionH).ClampToPage(pageW, pageH),
                            Math.Max(b0.Confidence, b1.Confidence),
                            b0.Category,
                            DetectionSource.Hybrid));
                    }
                }
            }

            if (mergedIndices.Count > 0)
            {
                for (int i = 0; i < regions.Count; i++)
                    if (!mergedIndices.Contains(i)) fusedList.Add(regions[i]);
                regions = fusedList.OrderBy(r => r.Box.Y).ThenBy(r => r.Box.X).ToList();
            }
        }

        // Exclusive 1-to-1 bipartite caption matching by lowest score
        var pairs = new List<(int FigIdx, int CapIdx, double Score)>();
        for (int f = 0; f < regions.Count; f++)
        {
            for (int c = 0; c < anchors.Count; c++)
            {
                if (TryScoreCaptionMatch(regions[f].Box, anchors[c], dominantVocabPrefix, out double score))
                    pairs.Add((f, c, score));
            }
        }

        pairs.Sort((a, b) =>
        {
            int cmp = a.Score.CompareTo(b.Score);
            if (cmp != 0) return cmp;
            cmp = a.FigIdx.CompareTo(b.FigIdx);
            return cmp != 0 ? cmp : a.CapIdx.CompareTo(b.CapIdx);
        });

        var figAssigned = new PageCaptionAnchor?[regions.Count];
        var capTaken = new bool[anchors.Count];
        foreach (var (figIdx, capIdx, _) in pairs)
        {
            if (figAssigned[figIdx] is not null || capTaken[capIdx])
                continue;
            figAssigned[figIdx] = anchors[capIdx];
            capTaken[capIdx] = true;
        }

        var result = new List<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source, PageCaptionAnchor? Anchor)>(regions.Count);
        for (int f = 0; f < regions.Count; f++)
        {
            var r = regions[f];
            result.Add((r.Box, r.Confidence, r.Category, r.Source, figAssigned[f]));
        }
        return result;
    }

    internal static bool TryScoreCaptionMatch(
        BoundingBox box,
        PageCaptionAnchor anchor,
        string? dominantVocabPrefix,
        out double score)
    {
        score = double.MaxValue;
        var cap = anchor.Box;
        double spanRight = cap.X + Math.Max(cap.Width, 60);
        bool horizAligned = spanRight >= box.X - 70 && cap.X <= box.Right + 70;
        double horizOverlap = Math.Min(box.Right, cap.Right) - Math.Max(box.X, cap.X);

        double dist = double.MaxValue;
        if (horizAligned)
        {
            double dyBelow = cap.Y - box.Bottom;
            double dyAbove = box.Y - cap.Bottom;
            if (dyBelow >= -36 && dyBelow <= 95 && cap.Y >= box.Y + box.Height * 0.45)
                dist = Math.Abs(dyBelow) + (horizOverlap > 0 ? 0.0 : 14.0);
            else if (dyAbove >= -28 && dyAbove <= 65 && cap.Bottom <= box.Y + box.Height * 0.55)
                dist = Math.Abs(dyAbove) + 12.0 + (horizOverlap > 0 ? 0.0 : 14.0);
        }

        // Side-column caption fallback (adjacent column with >=50% vertical overlap and <=55pt horizontal gap)
        if (dist == double.MaxValue)
        {
            double vertOverlap = Math.Min(box.Bottom, cap.Bottom) - Math.Max(box.Y, cap.Y);
            double minH = Math.Min(box.Height, cap.Height);
            if (vertOverlap >= Math.Max(6.0, minH * 0.5) && (cap.X >= box.Right || box.X >= cap.Right))
            {
                double horizGap = cap.X >= box.Right
                    ? cap.X - box.Right
                    : box.X - cap.Right;
                if (horizGap <= 55)
                    dist = horizGap + 22.0;
            }
        }

        if (dist == double.MaxValue)
            return false;

        if (!string.IsNullOrWhiteSpace(dominantVocabPrefix) &&
            string.Equals(anchor.Parsed.Prefix, dominantVocabPrefix, StringComparison.OrdinalIgnoreCase))
        {
            dist -= 6.0;
        }

        score = dist;
        return true;
    }

    internal static string? FindNearestNonFigureCaption(
        BoundingBox box,
        IReadOnlyList<ParsedTextSpan> textSpans)
    {
        string? best = null;
        double bestDist = double.MaxValue;

        foreach (var span in textSpans)
        {
            if (!FigureNumberNormalizer.IsNonFigureArtifactCaption(span.Text))
                continue;

            double spanRight = span.X + Math.Max(span.Width, 60);
            bool horizAligned = spanRight >= box.X - 55 && span.X <= box.Right + 55;
            if (!horizAligned)
                continue;

            bool insideTopBand = span.Y >= box.Y - 6 && span.Bottom <= box.Y + Math.Min(48.0, box.Height * 0.45);
            double dyAbove = box.Y - span.Bottom;
            double dyBelow = span.Y - box.Bottom;

            double dist = double.MaxValue;
            if (insideTopBand)
                dist = Math.Max(0, span.Y - box.Y);
            else if (dyAbove >= -24 && dyAbove <= 55 && span.Bottom <= box.Y + box.Height * 0.45)
                dist = Math.Abs(dyAbove);
            else if (dyBelow >= -24 && dyBelow <= 55 && span.Y >= box.Y + box.Height * 0.55)
                dist = Math.Abs(dyBelow) + 6;

            if (dist < bestDist)
            {
                bestDist = dist;
                best = span.Text.Trim();
            }
        }

        return best;
    }

    internal static BoundingBox CarveCaptionOutOfFigureBox(
        BoundingBox figBox,
        BoundingBox? captionBox,
        double pageW,
        double pageH)
    {
        if (captionBox is null)
            return figBox;

        if (Math.Min(figBox.Right, captionBox.Right) - Math.Max(figBox.X, captionBox.X) <= 0)
            return figBox;

        double top = figBox.Y;
        double bottom = figBox.Bottom;

        if (captionBox.Y >= figBox.Y + figBox.Height * 0.40 &&
            captionBox.Y - 2.0 < bottom &&
            captionBox.Y - 2.0 > top + 20.0)
        {
            bottom = captionBox.Y - 2.0;
        }
        else if (captionBox.Bottom <= figBox.Y + figBox.Height * 0.55 &&
                 captionBox.Bottom + 2.0 > top &&
                 captionBox.Bottom + 2.0 < bottom - 20.0)
        {
            top = captionBox.Bottom + 2.0;
        }

        return new BoundingBox(figBox.X, top, figBox.Width, Math.Max(4, bottom - top)).ClampToPage(pageW, pageH);
    }

    internal static FigureCategory RefineCategoryFromCaption(FigureCategory fallback, string? caption)
    {
        if (string.IsNullOrWhiteSpace(caption))
            return fallback;

        var lower = caption.TrimStart().ToLowerInvariant();
        if (lower.StartsWith("chart", StringComparison.Ordinal) || lower.StartsWith("plot", StringComparison.Ordinal) || lower.StartsWith("graph", StringComparison.Ordinal))
            return FigureCategory.Chart;
        if (lower.StartsWith("diagram", StringComparison.Ordinal) || lower.StartsWith("diag", StringComparison.Ordinal) || lower.StartsWith("scheme", StringComparison.Ordinal))
            return FigureCategory.Diagram;
        return fallback;
    }

    internal static bool IsCaptionText(string text) =>
        FigureNumberNormalizer.TryParseFigureCaption(text, out _);

    internal static string? ExtractShortLabel(string? caption) =>
        FigureNumberNormalizer.TryParseFigureCaption(caption, out var parsed) ? parsed.ShortLabel : null;
}
