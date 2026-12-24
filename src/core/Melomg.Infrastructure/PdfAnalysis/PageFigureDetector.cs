using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Infrastructure.Models;

namespace Melomg.Infrastructure.PdfAnalysis;

internal static class PageFigureDetector
{
    private const int TensorGridWidth = 80;
    private const int TensorGridHeight = 104;

    internal static List<DetectedFigureCandidate> DetectFiguresOnPage(
        OnnxProtobufEngine onnxEngine,
        ParsedPageScene scene,
        IReadOnlyList<ParsedTextSpan> mergedTextSpans,
        RenderedRgbBitmap? pageBitmap,
        double confidenceThreshold,
        double iouThreshold,
        NeuralLayoutOutput? neuralLayout = null,
        string? dominantVocabPrefix = null)
    {
        double pageW = scene.PageInfo.WidthPts;
        double pageH = scene.PageInfo.HeightPts;

        // 1. Group adjacent image tiles & filter tiny header/icon noise
        var meaningfulImages = FilterAndMergeImagePlacements(scene.ImagePlacements, pageW, pageH);

        // 2. O(N) spatial-grid clustering of vector graphics shapes (drops tables, booktabs rule-tables, and bordered prose callout boxes)
        var vectorClusters = ClusterVectorRegionsGrid(scene.VectorShapes, mergedTextSpans, pageW, pageH);

        // 3. Fuse composite vector+image diagrams (e.g., labeled multi-panel figures with arrows)
        var (compositeBoxes, consumedImages, consumedVectors) = BuildCompositeRegions(meaningfulImages, vectorClusters, mergedTextSpans, pageW, pageH);

        // 4. Build [3, H, W] input tensor only when falling back to managed heuristic layout inference
        List<BoundingBox> visualGraphicRegions = [];
        IReadOnlyList<OnnxRawDetection> onnxDetections;
        if (neuralLayout is not null)
        {
            onnxDetections = neuralLayout.Figures
                .Select(f => new OnnxRawDetection(
                    f.NormalizedBox.X,
                    f.NormalizedBox.Y,
                    f.NormalizedBox.Width,
                    f.NormalizedBox.Height,
                    f.Confidence,
                    f.Category))
                .ToList();
        }
        else
        {
            int plane = TensorGridWidth * TensorGridHeight;
            var tensor = new float[3 * plane];

            foreach (var img in meaningfulImages)
                PaintBoxIntoTensor(tensor, 0, TensorGridWidth, TensorGridHeight, img.Box, pageW, pageH, 1.0f);

            foreach (var cluster in vectorClusters)
            {
                float intensity = Math.Clamp(0.65f + cluster.ShapeCount * 0.04f, 0.65f, 1.0f);
                PaintBoxIntoTensor(tensor, plane, TensorGridWidth, TensorGridHeight, cluster.Box, pageW, pageH, intensity);
            }

            foreach (var comp in compositeBoxes)
                PaintBoxIntoTensor(tensor, 0, TensorGridWidth, TensorGridHeight, comp.Box, pageW, pageH, 0.95f);

            foreach (var text in mergedTextSpans)
            {
                bool looksLikeCaption = CaptionAnchorMatcher.IsCaptionText(text.Text);
                float weight = looksLikeCaption ? 0.95f : 0.25f;
                var textBox = new BoundingBox(
                    Math.Clamp(text.X, 0, Math.Max(0, pageW - 2)),
                    Math.Clamp(text.Y, 0, Math.Max(0, pageH - 2)),
                    Math.Clamp(Math.Max(text.Width, 24), 1, Math.Max(1, pageW - text.X)),
                    Math.Clamp(Math.Max(text.EffectiveHeight, 12), 1, Math.Max(1, pageH - text.Y)));
                PaintBoxIntoTensor(tensor, 2 * plane, TensorGridWidth, TensorGridHeight, textBox, pageW, pageH, weight);
            }

            if (pageBitmap is not null)
                visualGraphicRegions = VisualBoxRefiner.AugmentTensorWithRenderedVisualFeatures(tensor, plane, TensorGridWidth, TensorGridHeight, pageBitmap, mergedTextSpans, pageW, pageH);

            onnxDetections = onnxEngine.RunLayoutInference(
                tensor,
                TensorGridWidth,
                TensorGridHeight,
                confidenceThreshold: Math.Min(confidenceThreshold, 0.30),
                iouThreshold);
        }

        var neuralCaptionBoxes = neuralLayout is not null
            ? neuralLayout.CaptionNormalizedBoxes
                .Select(cb => new BoundingBox(
                    Math.Round(Math.Clamp(cb.X * pageW, 0, Math.Max(0, pageW - 4)), 2),
                    Math.Round(Math.Clamp(cb.Y * pageH, 0, Math.Max(0, pageH - 4)), 2),
                    Math.Round(Math.Clamp(cb.Width * pageW, 4, pageW), 2),
                    Math.Round(Math.Clamp(cb.Height * pageH, 4, pageH), 2)))
                .ToList()
            : [];

        // 6. Collect exact candidate boxes and fuse with ONNX predictions
        var regionList = new List<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source)>();

        foreach (var comp in compositeBoxes)
            regionList.Add((ClampToPage(comp.Box, pageW, pageH), comp.Confidence, comp.Category, DetectionSource.Hybrid));

        for (int i = 0; i < meaningfulImages.Count; i++)
        {
            if (consumedImages.Contains(i)) continue;
            var img = meaningfulImages[i];
            if (img.Box.Width < 38 || img.Box.Height < 30) continue;
            regionList.Add((ClampToPage(img.Box, pageW, pageH), 0.90, FigureCategory.Figure, DetectionSource.PageLayout));
        }

        for (int i = 0; i < vectorClusters.Count; i++)
        {
            if (consumedVectors.Contains(i)) continue;
            var vec = vectorClusters[i];
            regionList.Add((ClampToPage(vec.Box, pageW, pageH), vec.Confidence, vec.SuggestedCategory ?? FigureCategory.Diagram, DetectionSource.Hybrid));
        }

        List<PageCaptionAnchor>? offlineCaptionAnchors = neuralLayout is null
            ? CaptionAnchorMatcher.ExtractPageCaptionAnchors(mergedTextSpans, pageW, pageH)
            : null;

        bool HasNearbyFigureCaption(BoundingBox box) =>
            offlineCaptionAnchors is { Count: > 0 } &&
            offlineCaptionAnchors.Any(a => CaptionAnchorMatcher.TryScoreCaptionMatch(box, a, dominantVocabPrefix, out _));

        // Only promote heuristic visual-only blobs when real neural ONNX layout inference did not run
        if (neuralLayout is null)
        {
            foreach (var vBox in visualGraphicRegions)
            {
                bool covered = regionList.Any(r =>
                    r.Box.ComputeIoU(vBox) >= 0.20 ||
                    vBox.ComputeContainment(r.Box) >= 0.55 ||
                    r.Box.ComputeContainment(vBox) >= 0.55);
                if (covered)
                    continue;
                if (ComputeTextCoverageRatio(vBox, mergedTextSpans) > 0.35)
                    continue;
                if (!HasNearbyFigureCaption(vBox) && !(vBox.Width >= 95 && vBox.Height >= 70))
                    continue;

                regionList.Add((ClampToPage(vBox, pageW, pageH), 0.78, FigureCategory.Figure, DetectionSource.OnnxModel));
            }
        }

        var fused = new List<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source)>();
        var matchedRegionIndices = new HashSet<int>();

        foreach (var det in onnxDetections)
        {
            double bx = Math.Clamp(det.NormX * pageW, 0, Math.Max(0, pageW - 4));
            double by = Math.Clamp(det.NormY * pageH, 0, Math.Max(0, pageH - 4));
            double bw = Math.Clamp(det.NormWidth * pageW, 4, pageW - bx);
            double bh = Math.Clamp(det.NormHeight * pageH, 4, pageH - by);
            var onnxBox = new BoundingBox(Math.Round(bx, 2), Math.Round(by, 2), Math.Round(bw, 2), Math.Round(bh, 2));

            int bestIdx = -1;
            double bestOverlap = 0;
            for (int i = 0; i < regionList.Count; i++)
            {
                var rBox = regionList[i].Box;
                double overlap = Math.Max(onnxBox.ComputeIoU(rBox), rBox.ComputeContainment(onnxBox));
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0 && bestOverlap >= 0.25)
            {
                var r = regionList[bestIdx];
                BoundingBox addedBox;
                if (neuralLayout is not null)
                {
                    bool preferCleanStructuralHeader =
                        r.Source == DetectionSource.PageLayout &&
                        onnxBox.Y < 46 &&
                        r.Box.Y >= 46 &&
                        r.Box.ComputeContainment(onnxBox) >= 0.80 &&
                        onnxBox.Width <= r.Box.Width * 1.35;

                    addedBox = (onnxBox.ComputeIoU(r.Box) >= 0.45 && r.Source == DetectionSource.PageLayout) || preferCleanStructuralHeader
                        ? r.Box
                        : onnxBox;

                    double fusedConf = Math.Clamp(0.65 * det.Confidence + 0.35 * Math.Max(r.Confidence, 0.85), 0.0, 0.99);
                    var chosenCat = det.Category != FigureCategory.Figure ? det.Category : r.Category;
                    fused.Add((addedBox, fusedConf, chosenCat, DetectionSource.Hybrid));
                }
                else
                {
                    addedBox = r.Box;
                    double boostedConf = Math.Clamp(0.50 * det.Confidence + 0.50 * Math.Max(r.Confidence, 0.90), 0.0, 0.99);
                    var src = r.Source == DetectionSource.PageLayout ? DetectionSource.Hybrid : r.Source;
                    fused.Add((addedBox, boostedConf, r.Category, src));
                }

                matchedRegionIndices.Add(bestIdx);
                for (int i = 0; i < regionList.Count; i++)
                {
                    var rBox = regionList[i].Box;
                    if (rBox.ComputeContainment(addedBox) >= 0.55 || addedBox.ComputeIoU(rBox) >= 0.25)
                        matchedRegionIndices.Add(i);
                }
            }
            else if (det.Confidence >= (neuralLayout is not null ? confidenceThreshold : Math.Max(confidenceThreshold, 0.55)) &&
                     onnxBox.Width >= 32 && onnxBox.Height >= 24)
            {
                if (neuralLayout is null)
                {
                    bool isStructuredCategory = det.Category is FigureCategory.Table or FigureCategory.Box or FigureCategory.Formula or FigureCategory.Algorithm;
                    double textCoverage = ComputeTextCoverageRatio(onnxBox, mergedTextSpans);
                    if (!isStructuredCategory &&
                        (textCoverage > 0.45 ||
                         (!HasNearbyFigureCaption(onnxBox) && !(onnxBox.Width >= 95 && onnxBox.Height >= 70 && textCoverage <= 0.25))))
                    {
                        continue;
                    }
                }

                fused.Add((onnxBox, det.Confidence, det.Category, DetectionSource.OnnxModel));
                for (int i = 0; i < regionList.Count; i++)
                {
                    var rBox = regionList[i].Box;
                    if (rBox.ComputeContainment(onnxBox) >= 0.55 || onnxBox.ComputeIoU(rBox) >= 0.25)
                        matchedRegionIndices.Add(i);
                }
            }
        }

        for (int i = 0; i < regionList.Count; i++)
        {
            if (matchedRegionIndices.Contains(i))
                continue;

            var r = regionList[i];
            if (neuralLayout is not null)
            {
                if (r.Source == DetectionSource.PageLayout || r.Confidence >= 0.80)
                    fused.Add(r);
            }
            else
            {
                bool isUnmatchedVectorOrVisual = r.Source != DetectionSource.PageLayout;
                bool isStructuredCategory = r.Category is FigureCategory.Table or FigureCategory.Box or FigureCategory.Formula or FigureCategory.Algorithm;
                if (!isUnmatchedVectorOrVisual ||
                    isStructuredCategory ||
                    HasNearbyFigureCaption(r.Box) ||
                    (r.Confidence >= 0.80 && ComputeTextCoverageRatio(r.Box, mergedTextSpans) <= 0.45))
                {
                    fused.Add(r);
                }
            }
        }

        // 7. NMS + confidence filtering + containment absorption + caption pairing + label expansion + visual rim snap + ordering
        var filtered = fused
            .Where(x => x.Confidence >= confidenceThreshold)
            .OrderByDescending(x => x.Confidence)
            .ToList();

        var deduplicated = new List<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source)>();
        foreach (var item in filtered)
        {
            bool overlaps = deduplicated.Any(existing =>
                item.Box.ComputeIoU(existing.Box) > iouThreshold ||
                item.Box.ComputeContainment(existing.Box) > 0.72);
            if (overlaps)
                continue;

            if (item.Box.Area < pageW * pageH * 0.85)
            {
                deduplicated.RemoveAll(existing =>
                    existing.Box.ComputeContainment(item.Box) >= 0.65 &&
                    existing.Box.Area < item.Box.Area * 0.72);
            }

            deduplicated.Add(item);
        }

        var ordered = deduplicated
            .OrderBy(x => x.Box.Y)
            .ThenBy(x => x.Box.X)
            .Select(x => (
                Box: VisualBoxRefiner.TrimRunningHeaderAndFooter(x.Box, pageBitmap, mergedTextSpans, pageW, pageH),
                x.Confidence,
                x.Category,
                x.Source))
            .ToList();

        var assigned = CaptionAnchorMatcher.AssignCaptionsToPageFigures(
            ordered,
            mergedTextSpans,
            pageW,
            pageH,
            dominantVocabPrefix,
            precomputedAnchors: offlineCaptionAnchors);

        var candidates = new List<DetectedFigureCandidate>(assigned.Count);
        var claimedNeuralCaptionIndices = new HashSet<int>();
        int localSeq = 1;
        foreach (var (trimmedBox, confidence, category, source, anchor) in assigned)
        {
            var captionMatch = anchor?.Text;
            var captionBox = anchor?.Box;

            var parsedCap = anchor?.Parsed;
            if (neuralCaptionBoxes.Count > 0)
            {
                var (neuralCapBox, neuralCapIdx) = FindNearestNeuralCaptionBox(trimmedBox, neuralCaptionBoxes, claimedNeuralCaptionIndices);
                if (neuralCapBox is not null)
                {
                    bool overlapsExisting = captionBox is not null &&
                        neuralCapBox.X <= captionBox.Right + 8 && neuralCapBox.Right >= captionBox.X - 8 &&
                        neuralCapBox.Y <= captionBox.Bottom + 8 && neuralCapBox.Bottom >= captionBox.Y - 8;

                    if (captionBox is null || overlapsExisting)
                    {
                        var expanded = VisualBoxRefiner.ExpandRect(neuralCapBox, 4.0);
                        var overlappingSpans = mergedTextSpans
                            .Where(s => !string.IsNullOrWhiteSpace(s.Text) &&
                                        s.Right >= expanded.X && s.X <= expanded.Right &&
                                        s.Bottom >= expanded.Y && s.Y <= expanded.Bottom)
                            .OrderBy(s => Math.Round(s.Y / 4.0))
                            .ThenBy(s => s.X)
                            .Select(s => s.Text.Trim())
                            .ToList();
                        if (overlappingSpans.Count > 0)
                        {
                            string joinedCaption = string.Join(' ', overlappingSpans).Trim();
                            if (FigureNumberNormalizer.TryParseFigureCaption(joinedCaption, out var neuralParsed) &&
                                (captionMatch is null || joinedCaption.Length > captionMatch.Length))
                            {
                                captionBox = captionBox is null
                                    ? neuralCapBox
                                    : new BoundingBox(
                                        Math.Min(captionBox.X, neuralCapBox.X),
                                        Math.Min(captionBox.Y, neuralCapBox.Y),
                                        Math.Max(captionBox.Right, neuralCapBox.Right) - Math.Min(captionBox.X, neuralCapBox.X),
                                        Math.Max(captionBox.Bottom, neuralCapBox.Bottom) - Math.Min(captionBox.Y, neuralCapBox.Y)).ClampToPage(pageW, pageH);
                                captionMatch = joinedCaption;
                                parsedCap = neuralParsed;
                                claimedNeuralCaptionIndices.Add(neuralCapIdx);
                            }
                        }
                    }
                }
            }
            var resolvedCategory = CaptionAnchorMatcher.RefineCategoryFromCaption(category, captionMatch);
            var label = parsedCap?.ShortLabel ?? $"{resolvedCategory} p{scene.PageInfo.PageNumber}.{localSeq}";

            // Strictly carve matched caption out of crop bounds before & after label expansion and visual ink snapping
            var carvedBox = CaptionAnchorMatcher.CarveCaptionOutOfFigureBox(trimmedBox, captionBox, pageW, pageH);
            var refinedBox = VisualBoxRefiner.ExpandBoxWithAttachedLabels(carvedBox, mergedTextSpans, captionBox, pageW, pageH);
            if (pageBitmap is not null)
                refinedBox = VisualBoxRefiner.SnapBoxEdgesToVisualInk(refinedBox, pageBitmap, captionBox, pageW, pageH);
            refinedBox = CaptionAnchorMatcher.CarveCaptionOutOfFigureBox(refinedBox, captionBox, pageW, pageH);

            localSeq++;

            candidates.Add(new DetectedFigureCandidate(
                scene.PageInfo.PageNumber,
                resolvedCategory,
                refinedBox,
                Math.Round(confidence, 4),
                captionMatch,
                label,
                source,
                captionBox,
                parsedCap?.Prefix,
                parsedCap?.Number));
        }

        return AbsorbContainedSubFigures(candidates, pageW);
    }

    internal static List<DetectedFigureCandidate> AbsorbContainedSubFigures(
        List<DetectedFigureCandidate> candidates,
        double pageWidthPts = 0)
    {
        if (candidates.Count <= 1)
            return candidates;

        var byAreaDesc = candidates
            .Select((c, idx) => (Candidate: c, Index: idx, Area: c.BoundingBox.Area))
            .OrderByDescending(x => x.Area)
            .ToList();

        var suppressed = new HashSet<int>();
        foreach (var outer in byAreaDesc)
        {
            if (suppressed.Contains(outer.Index))
                continue;

            string? outerShort = CaptionAnchorMatcher.ExtractShortLabel(outer.Candidate.Caption);

            foreach (var inner in byAreaDesc)
            {
                if (inner.Index == outer.Index || suppressed.Contains(inner.Index))
                    continue;
                if (inner.Candidate.PageNumber != outer.Candidate.PageNumber)
                    continue;
                if (inner.Area >= outer.Area * 0.75)
                    continue;
                if (inner.Candidate.BoundingBox.ComputeContainment(outer.Candidate.BoundingBox) < 0.65)
                    continue;

                string? innerShort = CaptionAnchorMatcher.ExtractShortLabel(inner.Candidate.Caption);
                if (innerShort is not null &&
                    (outerShort is null || !string.Equals(outerShort, innerShort, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                suppressed.Add(inner.Index);
            }
        }

        var kept = candidates
            .Where((_, idx) => !suppressed.Contains(idx))
            .ToList();

        if (kept.Count <= 1)
            return kept;

        return OrderCandidatesInReadingOrder(kept, pageWidthPts);
    }

    private static List<DetectedFigureCandidate> OrderCandidatesInReadingOrder(
        List<DetectedFigureCandidate> kept,
        double pageWidthPts)
    {
        double pageW = pageWidthPts > 0
            ? pageWidthPts
            : Math.Max(612.0, kept.Max(c => c.BoundingBox.Right));

        var ordered = new List<DetectedFigureCandidate>(kept.Count);
        foreach (var pageGroup in kept.GroupBy(c => c.PageNumber).OrderBy(g => g.Key))
        {
            var pageItems = pageGroup.ToList();
            bool hasLeftOnly = pageItems.Any(c => c.BoundingBox.Right < pageW * 0.54);
            bool hasRightOnly = pageItems.Any(c => c.BoundingBox.X > pageW * 0.46);

            List<DetectedFigureCandidate> pageOrdered;
            if (hasLeftOnly && hasRightOnly)
            {
                var spanning = pageItems
                    .Where(c => !(c.BoundingBox.Right < pageW * 0.54) && !(c.BoundingBox.X > pageW * 0.46))
                    .OrderBy(c => c.BoundingBox.Y)
                    .ThenBy(c => c.BoundingBox.X)
                    .ToList();
                var columnItems = pageItems
                    .Where(c => c.BoundingBox.Right < pageW * 0.54 || c.BoundingBox.X > pageW * 0.46)
                    .ToList();

                int bandCount = spanning.Count + 1;
                var leftBands = Enumerable.Range(0, bandCount).Select(_ => new List<DetectedFigureCandidate>()).ToArray();
                var rightBands = Enumerable.Range(0, bandCount).Select(_ => new List<DetectedFigureCandidate>()).ToArray();

                foreach (var item in columnItems)
                {
                    double centerY = item.BoundingBox.Y + item.BoundingBox.Height * 0.5;
                    int band = 0;
                    while (band < spanning.Count && centerY >= spanning[band].BoundingBox.Y + spanning[band].BoundingBox.Height * 0.5)
                        band++;

                    if (item.BoundingBox.Right < pageW * 0.54)
                        leftBands[band].Add(item);
                    else
                        rightBands[band].Add(item);
                }

                pageOrdered = new List<DetectedFigureCandidate>(pageItems.Count);
                for (int b = 0; b < bandCount; b++)
                {
                    pageOrdered.AddRange(leftBands[b].OrderBy(c => c.BoundingBox.Y).ThenBy(c => c.BoundingBox.X));
                    pageOrdered.AddRange(rightBands[b].OrderBy(c => c.BoundingBox.Y).ThenBy(c => c.BoundingBox.X));
                    if (b < spanning.Count)
                        pageOrdered.Add(spanning[b]);
                }
            }
            else
            {
                pageOrdered = pageItems
                    .OrderBy(c => c.BoundingBox.Y)
                    .ThenBy(c => c.BoundingBox.X)
                    .ToList();
            }

            var seriesSlots = new Dictionary<string, List<(int Slot, int Ordinal, string Norm, DetectedFigureCandidate Candidate)>>(StringComparer.Ordinal);
            for (int slot = 0; slot < pageOrdered.Count; slot++)
            {
                var cand = pageOrdered[slot];
                string norm = FigureNumberNormalizer.NormalizeLookupNumber(cand.FigureNumber);
                if (FigureSequenceAnalyzer.TryParseSeriesOrdinal(norm, out var seriesKey, out int ordinal))
                {
                    if (!seriesSlots.TryGetValue(seriesKey, out var list))
                        seriesSlots[seriesKey] = list = [];
                    list.Add((slot, ordinal, norm, cand));
                }
            }

            foreach (var list in seriesSlots.Values)
            {
                if (list.Count <= 1) continue;
                var targetSlots = list.Select(x => x.Slot).OrderBy(s => s).ToList();
                var sortedCandidates = list
                    .OrderBy(x => x.Ordinal)
                    .ThenBy(x => x.Norm, StringComparer.Ordinal)
                    .ThenBy(x => x.Slot)
                    .Select(x => x.Candidate)
                    .ToList();
                for (int k = 0; k < targetSlots.Count; k++)
                    pageOrdered[targetSlots[k]] = sortedCandidates[k];
            }

            ordered.AddRange(pageOrdered);
        }

        return ordered;
    }

    private static double ComputeTextCoverageRatio(BoundingBox box, IReadOnlyList<ParsedTextSpan> textSpans)
    {
        if (box.Area <= 0) return 0;
        double textArea = 0;
        foreach (var s in textSpans)
        {
            if (string.IsNullOrWhiteSpace(s.Text)) continue;
            double ix = Math.Max(0, Math.Min(box.Right, s.Right) - Math.Max(box.X, s.X));
            double iy = Math.Max(0, Math.Min(box.Bottom, s.Bottom) - Math.Max(box.Y, s.Y));
            if (ix > 0 && iy > 0)
                textArea += ix * iy;
        }
        return Math.Min(1.0, textArea / box.Area);
    }

    private static (BoundingBox? Box, int Index) FindNearestNeuralCaptionBox(
        BoundingBox figureBox,
        IReadOnlyList<BoundingBox> neuralCaptions,
        HashSet<int> claimedIndices)
    {
        BoundingBox? best = null;
        int bestIdx = -1;
        double bestDist = 75.0;
        for (int i = 0; i < neuralCaptions.Count; i++)
        {
            if (claimedIndices.Contains(i))
                continue;

            var cb = neuralCaptions[i];
            double overlapX = Math.Max(0, Math.Min(figureBox.Right, cb.Right) - Math.Max(figureBox.X, cb.X));
            if (overlapX <= 0 && Math.Abs((cb.X + cb.Width * 0.5) - (figureBox.X + figureBox.Width * 0.5)) > figureBox.Width * 0.65)
                continue;

            bool isBottomSide = cb.Y >= figureBox.Bottom - 32 && cb.Y >= figureBox.Y + figureBox.Height * 0.45;
            bool isTopSide = cb.Bottom <= figureBox.Y + 28 && cb.Bottom <= figureBox.Y + figureBox.Height * 0.55;
            double dist = isBottomSide
                ? Math.Abs(cb.Y - figureBox.Bottom)
                : (isTopSide ? Math.Abs(figureBox.Y - cb.Bottom) + 8 : 999);

            if (dist < bestDist)
            {
                bestDist = dist;
                best = cb;
                bestIdx = i;
            }
        }
        return (best, bestIdx);
    }

    private sealed record VectorCluster(BoundingBox Box, int ShapeCount, double Confidence, FigureCategory? SuggestedCategory);
    private sealed record MergedImageGroup(BoundingBox Box);
    private sealed record CompositeRegion(BoundingBox Box, double Confidence, FigureCategory Category);

    internal static List<ParsedTextSpan> MergeTextSpansOnSameLine(IReadOnlyList<ParsedTextSpan> rawSpans, double maxGapPts = 14.0)
    {
        if (rawSpans.Count <= 1)
            return [.. rawSpans];

        // Cluster by vertical proximity first so near-threshold baselines do not scramble column order.
        var byY = rawSpans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .OrderBy(s => s.Y)
            .ThenBy(s => s.X)
            .ToList();

        var sorted = new List<ParsedTextSpan>(byY.Count);
        int idx = 0;
        while (idx < byY.Count)
        {
            int bandStart = idx;
            double bandAnchorY = byY[idx].Y;
            idx++;
            while (idx < byY.Count && Math.Abs(byY[idx].Y - bandAnchorY) <= 3.0)
                idx++;

            var band = byY.GetRange(bandStart, idx - bandStart);
            band.Sort((a, b) => a.X.CompareTo(b.X));
            sorted.AddRange(band);
        }

        var merged = new List<ParsedTextSpan>(sorted.Count);
        foreach (var span in sorted)
        {
            if (merged.Count > 0)
            {
                var prev = merged[^1];
                bool sameLine = Math.Abs(prev.Y - span.Y) <= 4.0;
                double gap = span.X - (prev.X + prev.Width);
                double allowedGap = Math.Min(maxGapPts, Math.Max(5.0, Math.Max(prev.FontSize, span.FontSize) * 0.85));
                bool isCaptionSameFontContinuation =
                    CaptionAnchorMatcher.IsCaptionText(prev.Text) &&
                    !CaptionAnchorMatcher.IsCaptionText(span.Text) &&
                    Math.Abs(prev.FontSize - span.FontSize) <= 0.4 &&
                    !(prev.X < 90 && span.X >= 300) &&
                    span.X > prev.X + prev.Width * 0.65;
                double minGap = isCaptionSameFontContinuation
                    ? -Math.Max(12.0, prev.Width * 0.25)
                    : -12.0;
                bool startsNewCaptionAfterText =
                    CaptionAnchorMatcher.IsCaptionText(span.Text) &&
                    !string.IsNullOrWhiteSpace(prev.Text) &&
                    prev.Text.Trim().Length > 10;
                if (sameLine && !startsNewCaptionAfterText && gap >= minGap && gap <= allowedGap)
                {
                    string sep = (prev.Text.EndsWith(' ') || span.Text.StartsWith(' ') || gap < 1.5) ? "" : " ";
                    string combinedText = prev.Text + sep + span.Text;
                    double newRight = Math.Max(prev.X + prev.Width, span.X + span.Width);
                    double newX = Math.Min(prev.X, span.X);
                    double newY = Math.Min(prev.Y, span.Y);
                    double newBottom = Math.Max(prev.Bottom, span.Bottom);
                    PdfQuad? mergedQuad = null;
                    if (prev.Quad is not null && span.Quad is not null &&
                        prev.Quad.IsAxisAligned() && span.Quad.IsAxisAligned())
                    {
                        mergedQuad = new PdfQuad(
                            new PdfPoint(newX, newBottom),
                            new PdfPoint(newRight, newBottom),
                            new PdfPoint(newRight, newY),
                            new PdfPoint(newX, newY));
                    }
                    merged[^1] = new ParsedTextSpan(
                        newX,
                        newY,
                        newRight - newX,
                        Math.Max(prev.FontSize, span.FontSize),
                        combinedText,
                        newBottom - newY,
                        mergedQuad,
                        prev.FontName ?? span.FontName,
                        prev.IsBold || span.IsBold,
                        prev.IsItalic && span.IsItalic);
                    continue;
                }
            }

            merged.Add(span);
        }

        return merged;
    }

    private static List<MergedImageGroup> FilterAndMergeImagePlacements(
        IReadOnlyList<ParsedImagePlacement> placements,
        double pageW,
        double pageH)
    {
        // Ignore running header/footer strips and microscopic artifacts (< 14 pts)
        var valid = placements
            .Where(p => p.Box.Width >= 14 && p.Box.Height >= 14)
            .Where(p => !IsHeaderOrFooterStrip(p.Box, pageH))
            .Where(p => !(p.Box.Width > pageW * 0.94 && p.Box.Height > pageH * 0.94))
            .ToList();

        if (valid.Count == 0)
            return [];

        // Grid/BFS merge for tiled raster strips (gap <= 8 pts)
        var groups = new List<MergedImageGroup>();
        var visited = new bool[valid.Count];

        for (int i = 0; i < valid.Count; i++)
        {
            if (visited[i]) continue;
            visited[i] = true;

            double minX = valid[i].Box.X;
            double minY = valid[i].Box.Y;
            double maxX = valid[i].Box.Right;
            double maxY = valid[i].Box.Bottom;

            var q = new Queue<int>();
            q.Enqueue(i);
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                var curBox = valid[cur].Box;
                for (int j = 0; j < valid.Count; j++)
                {
                    if (visited[j]) continue;
                    var b = valid[j].Box;
                    if (b.X <= curBox.Right + 8 && b.Right >= curBox.X - 8 &&
                        b.Y <= curBox.Bottom + 8 && b.Bottom >= curBox.Y - 8)
                    {
                        visited[j] = true;
                        minX = Math.Min(minX, b.X);
                        minY = Math.Min(minY, b.Y);
                        maxX = Math.Max(maxX, b.Right);
                        maxY = Math.Max(maxY, b.Bottom);
                        q.Enqueue(j);
                    }
                }
            }

            var box = new BoundingBox(Math.Round(minX, 2), Math.Round(minY, 2), Math.Round(maxX - minX, 2), Math.Round(maxY - minY, 2));
            groups.Add(new MergedImageGroup(box));
        }

        return groups;
    }

    private static List<VectorCluster> ClusterVectorRegionsGrid(
        IReadOnlyList<ParsedVectorShape> shapes,
        IReadOnlyList<ParsedTextSpan> textSpans,
        double pageW,
        double pageH)
    {
        var meaningful = shapes.Where(s =>
        {
            if (s.Bounds.Width < 8 && s.Bounds.Height < 8)
                return false;
            if (s.Bounds.Width > pageW * 0.90 && s.Bounds.Height > pageH * 0.90)
                return false;
            if (IsHeaderOrFooterStrip(s.Bounds, pageH))
                return false;
            return true;
        }).ToList();

        if (meaningful.Count == 0)
            return [];

        const double cellSize = 20.0;
        int gridCols = Math.Max(1, (int)Math.Ceiling(pageW / cellSize));
        int gridRows = Math.Max(1, (int)Math.Ceiling(pageH / cellSize));

        var cellBuckets = new Dictionary<long, List<int>>();
        var shapeCells = new (int X0, int Y0, int X1, int Y1)[meaningful.Count];

        for (int i = 0; i < meaningful.Count; i++)
        {
            var b = meaningful[i].Bounds;
            int x0 = Math.Clamp((int)Math.Floor(b.X / cellSize), 0, gridCols - 1);
            int y0 = Math.Clamp((int)Math.Floor(b.Y / cellSize), 0, gridRows - 1);
            int x1 = Math.Clamp((int)Math.Floor(b.Right / cellSize), x0, gridCols - 1);
            int y1 = Math.Clamp((int)Math.Floor(b.Bottom / cellSize), y0, gridRows - 1);
            shapeCells[i] = (x0, y0, x1, y1);

            for (int cy = y0; cy <= y1; cy++)
            {
                for (int cx = x0; cx <= x1; cx++)
                {
                    long key = ((long)cy << 32) | (uint)cx;
                    if (!cellBuckets.TryGetValue(key, out var list))
                    {
                        list = [];
                        cellBuckets[key] = list;
                    }
                    list.Add(i);
                }
            }
        }

        var assigned = new bool[meaningful.Count];
        var clusters = new List<VectorCluster>();
        var queue = new Queue<int>();

        for (int i = 0; i < meaningful.Count; i++)
        {
            if (assigned[i]) continue;
            assigned[i] = true;
            queue.Enqueue(i);

            double minX = meaningful[i].Bounds.X;
            double minY = meaningful[i].Bounds.Y;
            double maxX = meaningful[i].Bounds.Right;
            double maxY = meaningful[i].Bounds.Bottom;
            int count = 0;
            int rectCount = 0;
            int lineCount = 0;
            int thinRuleCount = 0;

            while (queue.Count > 0)
            {
                int curr = queue.Dequeue();
                var shape = meaningful[curr];
                minX = Math.Min(minX, shape.Bounds.X);
                minY = Math.Min(minY, shape.Bounds.Y);
                maxX = Math.Max(maxX, shape.Bounds.Right);
                maxY = Math.Max(maxY, shape.Bounds.Bottom);
                count++;
                if (shape.IsRectangle) rectCount++;
                if (Math.Min(shape.Bounds.Width, shape.Bounds.Height) <= 3.5 && Math.Max(shape.Bounds.Width, shape.Bounds.Height) >= 24)
                    thinRuleCount++;
                lineCount += Math.Max(1, shape.SegmentCount);

                var (x0, y0, x1, y1) = shapeCells[curr];
                int nx0 = Math.Max(0, x0 - 1);
                int ny0 = Math.Max(0, y0 - 1);
                int nx1 = Math.Min(gridCols - 1, x1 + 1);
                int ny1 = Math.Min(gridRows - 1, y1 + 1);

                for (int cy = ny0; cy <= ny1; cy++)
                {
                    for (int cx = nx0; cx <= nx1; cx++)
                    {
                        long key = ((long)cy << 32) | (uint)cx;
                        if (!cellBuckets.TryGetValue(key, out var bucket))
                            continue;

                        foreach (int neighbor in bucket)
                        {
                            if (assigned[neighbor]) continue;
                            var nb = meaningful[neighbor].Bounds;
                            var cb = shape.Bounds;
                            if (nb.X <= cb.Right + 18 && nb.Right >= cb.X - 18 &&
                                nb.Y <= cb.Bottom + 18 && nb.Bottom >= cb.Y - 18)
                            {
                                assigned[neighbor] = true;
                                queue.Enqueue(neighbor);
                            }
                        }
                    }
                }
            }

            double w = maxX - minX;
            double h = maxY - minY;
            // Preserve compact chemical structures/vector schemes (>= 4 segments) as well as standard vector diagrams/tables/boxes
            bool isCompactVectorScheme = w >= 32 && h >= 22 && lineCount >= 4 && count >= 2;
            if (!isCompactVectorScheme && (w < 48 || h < 34 || count < 3))
                continue;
            if (w > pageW * 0.90 && h > pageH * 0.85)
                continue;

            var box = new BoundingBox(Math.Round(minX, 2), Math.Round(minY, 2), Math.Round(w, 2), Math.Round(h, 2));

            // Classify gridded tables, booktabs rule-tables, and bordered callout boxes instead of dropping them
            FigureCategory cat;
            double confidence = Math.Clamp(0.68 + Math.Min(count, 16) * 0.018, 0.68, 0.96);
            if ((rectCount >= count * 0.65 && count >= 4 && IsTabularTextGridInside(box, textSpans)) ||
                (thinRuleCount >= count * 0.65 && IsTabularTextGridInside(box, textSpans)))
            {
                cat = FigureCategory.Table;
                confidence = Math.Max(confidence, 0.84);
            }
            else if (rectCount >= 1 && count <= 8 && IsProseCalloutBox(box, textSpans))
            {
                cat = FigureCategory.Box;
                confidence = Math.Max(confidence, 0.80);
            }
            else if (rectCount >= count * 0.65 && count >= 4)
            {
                cat = FigureCategory.Table;
            }
            else
            {
                cat = lineCount >= count * 2 ? FigureCategory.Chart : FigureCategory.Diagram;
            }

            clusters.Add(new VectorCluster(box, count, confidence, cat));
        }

        return clusters;
    }

    private static (List<CompositeRegion> Composites, HashSet<int> ConsumedImages, HashSet<int> ConsumedVectors)
        BuildCompositeRegions(
            List<MergedImageGroup> images,
            List<VectorCluster> vectors,
            IReadOnlyList<ParsedTextSpan> textSpans,
            double pageW,
            double pageH)
    {
        var composites = new List<CompositeRegion>();
        var consumedImages = new HashSet<int>();
        var consumedVectors = new HashSet<int>();

        int total = images.Count + vectors.Count;
        if (total == 0)
            return (composites, consumedImages, consumedVectors);

        var boxes = new BoundingBox[total];
        for (int i = 0; i < images.Count; i++) boxes[i] = images[i].Box;
        for (int i = 0; i < vectors.Count; i++) boxes[images.Count + i] = vectors[i].Box;

        var visited = new bool[total];
        for (int i = 0; i < total; i++)
        {
            if (visited[i]) continue;
            visited[i] = true;

            var compNodes = new List<int> { i };
            var q = new Queue<int>();
            q.Enqueue(i);

            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                var curBox = boxes[cur];
                for (int j = 0; j < total; j++)
                {
                    if (visited[j]) continue;
                    var jb = boxes[j];
                    if (jb.X <= curBox.Right + 24 && jb.Right >= curBox.X - 24 &&
                        jb.Y <= curBox.Bottom + 24 && jb.Bottom >= curBox.Y - 24)
                    {
                        visited[j] = true;
                        compNodes.Add(j);
                        q.Enqueue(j);
                    }
                }
            }

            if (compNodes.Count <= 1)
                continue;

            int imgMembers = compNodes.Count(idx => idx < images.Count);
            int vecMembers = compNodes.Count(idx => idx >= images.Count);
            if (imgMembers == 0 && vecMembers < 2)
                continue;

            double minX = compNodes.Min(idx => boxes[idx].X);
            double minY = compNodes.Min(idx => boxes[idx].Y);
            double maxX = compNodes.Max(idx => boxes[idx].Right);
            double maxY = compNodes.Max(idx => boxes[idx].Bottom);
            double w = maxX - minX;
            double h = maxY - minY;
            if (w > pageW * 0.94 && h > pageH * 0.90)
                continue;

            foreach (int idx in compNodes)
            {
                if (idx < images.Count) consumedImages.Add(idx);
                else consumedVectors.Add(idx - images.Count);
            }

            var box = new BoundingBox(Math.Round(minX, 2), Math.Round(minY, 2), Math.Round(w, 2), Math.Round(h, 2));
            var cat = imgMembers > 0 ? FigureCategory.Figure : FigureCategory.Diagram;
            double conf = Math.Clamp(0.84 + Math.Min(compNodes.Count, 6) * 0.02, 0.84, 0.96);
            composites.Add(new CompositeRegion(box, conf, cat));
        }

        // Also promote any caption-anchored cluster/image pairs separated up to 48 pts horizontally under the same Fig. caption
        foreach (var cap in textSpans)
        {
            if (!CaptionAnchorMatcher.IsCaptionText(cap.Text)) continue;
            var unconsumedNearby = new List<int>();
            for (int i = 0; i < images.Count; i++)
            {
                if (consumedImages.Contains(i)) continue;
                var b = images[i].Box;
                if (b.Bottom <= cap.Y + 14 && cap.Y - b.Bottom <= 55 && b.Right >= cap.X - 40 && b.X <= cap.X + Math.Max(cap.Width, 180) + 40)
                    unconsumedNearby.Add(i);
            }

            if (unconsumedNearby.Count >= 2)
            {
                double minX = unconsumedNearby.Min(i => images[i].Box.X);
                double minY = unconsumedNearby.Min(i => images[i].Box.Y);
                double maxX = unconsumedNearby.Max(i => images[i].Box.Right);
                double maxY = unconsumedNearby.Max(i => images[i].Box.Bottom);
                if (maxX - minX <= pageW * 0.92 && maxY - minY <= pageH * 0.80)
                {
                    foreach (int idx in unconsumedNearby) consumedImages.Add(idx);
                    composites.Add(new CompositeRegion(
                        new BoundingBox(Math.Round(minX, 2), Math.Round(minY, 2), Math.Round(maxX - minX, 2), Math.Round(maxY - minY, 2)),
                        0.92,
                        FigureCategory.Figure));
                }
            }
        }

        return (composites, consumedImages, consumedVectors);
    }

    private static bool IsHeaderOrFooterStrip(BoundingBox box, double pageH)
    {
        bool inTopHeader = box.Bottom <= 48 && box.Height <= 46;
        bool inBottomFooter = box.Y >= pageH - 42 && box.Height <= 42;
        return inTopHeader || inBottomFooter;
    }

    private static void PaintBoxIntoTensor(
        float[] tensor,
        int planeOffset,
        int gridW,
        int gridH,
        BoundingBox box,
        double pageW,
        double pageH,
        float value)
    {
        int x0 = Math.Clamp((int)Math.Floor((box.X / pageW) * gridW), 0, gridW - 1);
        int x1 = Math.Clamp((int)Math.Ceiling((box.Right / pageW) * gridW) - 1, x0, gridW - 1);
        int y0 = Math.Clamp((int)Math.Floor((box.Y / pageH) * gridH), 0, gridH - 1);
        int y1 = Math.Clamp((int)Math.Ceiling((box.Bottom / pageH) * gridH) - 1, y0, gridH - 1);

        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                int idx = planeOffset + y * gridW + x;
                if (value > tensor[idx])
                    tensor[idx] = value;
            }
        }
    }

    private static BoundingBox ClampToPage(BoundingBox box, double pageW, double pageH) =>
        box.ClampToPage(pageW, pageH);

    private static bool IsTabularTextGridInside(BoundingBox box, IReadOnlyList<ParsedTextSpan> textSpans)
    {
        var inside = textSpans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text) &&
                        s.X + s.Width * 0.5 >= box.X - 4 && s.X + s.Width * 0.5 <= box.Right + 4 &&
                        s.Y + s.EffectiveHeight * 0.5 >= box.Y - 4 && s.Y + s.EffectiveHeight * 0.5 <= box.Bottom + 4)
            .OrderBy(s => s.Y)
            .ThenBy(s => s.X)
            .ToList();

        if (inside.Count < 4) return false;

        int multiColRows = 0;
        int i = 0;
        while (i < inside.Count)
        {
            double rowY = inside[i].Y;
            int j = i + 1;
            while (j < inside.Count && Math.Abs(inside[j].Y - rowY) <= 4.0)
                j++;

            int cols = 1;
            double prevRight = inside[i].Right;
            for (int k = i + 1; k < j; k++)
            {
                if (inside[k].X - prevRight >= 12.0)
                    cols++;
                prevRight = Math.Max(prevRight, inside[k].Right);
            }
            if (cols >= 2) multiColRows++;
            i = j;
        }

        return multiColRows >= 2;
    }

    internal static bool IsProseCalloutBox(BoundingBox box, IReadOnlyList<ParsedTextSpan> textSpans)
    {
        var inside = textSpans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text) &&
                        s.X + s.Width * 0.5 >= box.X && s.X + s.Width * 0.5 <= box.Right &&
                        s.Y + s.EffectiveHeight * 0.5 >= box.Y && s.Y + s.EffectiveHeight * 0.5 <= box.Bottom)
            .ToList();

        if (inside.Any(s =>
            {
                string t = s.Text.TrimStart();
                return t.StartsWith("Box ", StringComparison.OrdinalIgnoreCase) ||
                       t.StartsWith("Text Box", StringComparison.OrdinalIgnoreCase) ||
                       t.StartsWith("Sidebar", StringComparison.OrdinalIgnoreCase) ||
                       t.StartsWith("Callout", StringComparison.OrdinalIgnoreCase);
            }))
        {
            return true;
        }

        int proseLines = inside.Count(s =>
        {
            string t = s.Text.Trim();
            return t.Length >= 20 && t.Contains(' ', StringComparison.Ordinal);
        });
        return proseLines >= 3;
    }
}
