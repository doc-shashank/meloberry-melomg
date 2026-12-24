using Melomg.Domain.Documents;

namespace Melomg.Infrastructure.Models;

internal static class YoloLayoutDecoder
{
    private static readonly string[] DocStructBenchClasses =
    [
        "title", "plain text", "abandon", "figure", "figure_caption",
        "table", "table_caption", "table_footnote", "isolate_formula", "formula_caption"
    ];

    internal static (float[] TensorData, float Scale, float PadX, float PadY) LetterboxRgbToNchwFloat(
        byte[] rgbPixels, int srcWidth, int srcHeight, int targetWidth, int targetHeight)
    {
        float scale = Math.Min((float)targetWidth / Math.Max(1, srcWidth), (float)targetHeight / Math.Max(1, srcHeight));
        int scaledW = Math.Max(1, (int)Math.Round(srcWidth * scale));
        int scaledH = Math.Max(1, (int)Math.Round(srcHeight * scale));
        float padX = (targetWidth - scaledW) * 0.5f;
        float padY = (targetHeight - scaledH) * 0.5f;

        int plane = targetWidth * targetHeight;
        var tensor = new float[3 * plane];
        Array.Fill(tensor, 114f / 255f);

        int startX = Math.Clamp((int)Math.Floor(padX), 0, targetWidth - 1);
        int endX = Math.Clamp((int)Math.Ceiling(padX + scaledW), 0, targetWidth);
        int startY = Math.Clamp((int)Math.Floor(padY), 0, targetHeight - 1);
        int endY = Math.Clamp((int)Math.Ceiling(padY + scaledH), 0, targetHeight);
        const float inv255 = 1f / 255f;

        for (int ty = startY; ty < endY; ty++)
        {
            float sy = Math.Clamp((ty - padY) / scale, 0f, Math.Max(0, srcHeight - 1));
            int y0 = (int)Math.Floor(sy), y1 = Math.Min(y0 + 1, srcHeight - 1);
            float fy = sy - y0;

            for (int tx = startX; tx < endX; tx++)
            {
                float sx = Math.Clamp((tx - padX) / scale, 0f, Math.Max(0, srcWidth - 1));
                int x0 = (int)Math.Floor(sx), x1 = Math.Min(x0 + 1, srcWidth - 1);
                float fx = sx - x0;

                int i00 = (y0 * srcWidth + x0) * 3, i10 = (y0 * srcWidth + x1) * 3;
                int i01 = (y1 * srcWidth + x0) * 3, i11 = (y1 * srcWidth + x1) * 3;
                float w00 = (1f - fx) * (1f - fy), w10 = fx * (1f - fy), w01 = (1f - fx) * fy, w11 = fx * fy;
                int dst = ty * targetWidth + tx;

                for (int c = 0; c < 3; c++)
                    tensor[c * plane + dst] = (rgbPixels[i00 + c] * w00 + rgbPixels[i10 + c] * w10 + rgbPixels[i01 + c] * w01 + rgbPixels[i11 + c] * w11) * inv255;
            }
        }

        return (tensor, scale, padX, padY);
    }

    internal static NeuralLayoutOutput DecodeYoloOutput(
        ReadOnlySpan<float> data, ReadOnlySpan<int> dims, int inputW, int inputH, float scale, float padX, float padY,
        int origWidth, int origHeight, double confidenceThreshold, double iouThreshold, IReadOnlyList<string>? customClasses = null)
    {
        var rawFigures = new List<(BoundingBox Box, double Score, FigureCategory Category, string Label)>();
        var rawCaptions = new List<(BoundingBox Box, double Score)>();
        var rawTextRegions = new List<(BoundingBox Box, double Score, bool IsTitle)>();
        bool needsNms = false;

        if (dims.Length == 3 && dims[0] == 1)
        {
            int expectedClasses = customClasses is { Count: > 0 } ? customClasses.Count : DocStructBenchClasses.Length;
            bool matchesV8Classes = dims[1] >= 5 && dims[1] - 4 == expectedClasses;
            bool matchesV5Classes = dims[2] >= 6 && dims[2] - 5 == expectedClasses;

            bool isYoloV10 = dims[2] == 6 &&
                             customClasses is not { Count: 1 } &&
                             !(matchesV8Classes && !matchesV5Classes);

            bool isTransposedV8 = !isYoloV10 &&
                                  dims[1] >= 5 && dims[1] <= 128 &&
                                  ((matchesV8Classes && !matchesV5Classes) ||
                                   (!matchesV5Classes && dims[2] > dims[1]));

            bool isYoloV5 = !isYoloV10 && !isTransposedV8 && dims[2] >= 6 && dims[2] <= 130;

            if (isYoloV10)
            {
                for (int r = 0; r < dims[1] && (long)r * 6 + 5 < data.Length; r++)
                {
                    int o = r * 6;
                    float score = data[o + 4];
                    if (score < confidenceThreshold) continue;
                    float x1 = data[o], y1 = data[o + 1], x2 = data[o + 2], y2 = data[o + 3];
                    if (x2 <= 2f && y2 <= 2f && inputW > 32) { x1 *= inputW; x2 *= inputW; y1 *= inputH; y2 *= inputH; }
                    ClassifyAndCollect(x1, y1, x2, y2, score, (int)Math.Round(data[o + 5]), inputW, inputH, scale, padX, padY, origWidth, origHeight, customClasses, rawFigures, rawCaptions, rawTextRegions);
                }
            }
            else if (isTransposedV8)
            {
                needsNms = true;
                int channels = dims[1], anchors = dims[2], numClasses = channels - 4;
                int maxSafeAnchors = anchors > 0 ? Math.Min(anchors, data.Length / channels) : 0;

                for (int a = 0; a < maxSafeAnchors; a++)
                {
                    int bestCls = 0;
                    float bestProb = 0f;
                    for (int c = 0; c < numClasses; c++)
                    {
                        int idx = (4 + c) * anchors + a;
                        if ((uint)idx >= (uint)data.Length) break;
                        if (data[idx] > bestProb) { bestProb = data[idx]; bestCls = c; }
                    }

                    if (bestProb < confidenceThreshold || 3 * anchors + a >= data.Length) continue;
                    CollectCenterBox(data[a], data[anchors + a], data[2 * anchors + a], data[3 * anchors + a], bestProb, bestCls);
                }
            }
            else if (isYoloV5)
            {
                needsNms = true;
                int rows = dims[1], stride = dims[2], numClasses = stride - 5;

                for (int r = 0; r < rows && (long)r * stride + stride - 1 < data.Length; r++)
                {
                    int o = r * stride;
                    float objConf = data[o + 4];
                    if (objConf < 0.01f) continue;

                    int bestCls = 0;
                    float bestClsProb = 0f;
                    for (int c = 0; c < numClasses; c++)
                    {
                        float p = data[o + 5 + c];
                        if (p > bestClsProb) { bestClsProb = p; bestCls = c; }
                    }

                    float score = objConf * bestClsProb;
                    if (score >= confidenceThreshold)
                        CollectCenterBox(data[o], data[o + 1], data[o + 2], data[o + 3], score, bestCls);
                }
            }
        }

        void CollectCenterBox(float cx, float cy, float w, float h, float score, int cls)
        {
            if (w <= 2f && h <= 2f && inputW > 32) { cx *= inputW; w *= inputW; cy *= inputH; h *= inputH; }
            ClassifyAndCollect(cx - w * 0.5f, cy - h * 0.5f, cx + w * 0.5f, cy + h * 0.5f, score, cls, inputW, inputH, scale, padX, padY, origWidth, origHeight, customClasses, rawFigures, rawCaptions, rawTextRegions);
        }

        var keptFigures = new List<NeuralFigureBox>();
        double figNmsIou = needsNms ? iouThreshold : Math.Max(0.70, iouThreshold);
        foreach (var cand in rawFigures.OrderByDescending(f => f.Score))
        {
            if (!keptFigures.Any(k => k.NormalizedBox.ComputeIoU(cand.Box) > figNmsIou))
                keptFigures.Add(new NeuralFigureBox(cand.Box, Math.Round(cand.Score, 4), cand.Category, cand.Label));
        }

        var keptCaptions = new List<BoundingBox>();
        foreach (var cap in rawCaptions.OrderByDescending(c => c.Score))
        {
            if (!keptCaptions.Any(k => k.ComputeIoU(cap.Box) > 0.65))
                keptCaptions.Add(cap.Box);
        }

        var keptText = new List<NeuralTextRegion>();
        foreach (var tr in rawTextRegions.OrderByDescending(t => t.Score))
        {
            if (!keptText.Any(k => k.NormalizedBox.ComputeIoU(tr.Box) > 0.65))
                keptText.Add(new NeuralTextRegion(tr.Box, Math.Round(tr.Score, 4), tr.IsTitle));
        }

        return new NeuralLayoutOutput(keptFigures, keptCaptions, keptText.Count > 0 ? keptText : null);
    }

    private static void ClassifyAndCollect(
        float x1, float y1, float x2, float y2, float score, int classId,
        int inputW, int inputH, float scale, float padX, float padY, int origWidth, int origHeight,
        IReadOnlyList<string>? customClasses,
        List<(BoundingBox Box, double Score, FigureCategory Category, string Label)> figures,
        List<(BoundingBox Box, double Score)> captions,
        List<(BoundingBox Box, double Score, bool IsTitle)> textRegions)
    {
        float denomW = Math.Max(1f, origWidth * scale), denomH = Math.Max(1f, origHeight * scale);
        double nx1 = Math.Clamp((x1 - padX) / denomW, 0.0, 1.0), ny1 = Math.Clamp((y1 - padY) / denomH, 0.0, 1.0);
        double nx2 = Math.Clamp((x2 - padX) / denomW, 0.0, 1.0), ny2 = Math.Clamp((y2 - padY) / denomH, 0.0, 1.0);
        double nw = nx2 - nx1, nh = ny2 - ny1;
        if (nw < 0.015 || nh < 0.015) return;

        var normBox = new BoundingBox(nx1, ny1, nw, nh);
        var labels = customClasses is { Count: > 0 } ? customClasses : DocStructBenchClasses;
        if (classId < 0 || classId >= labels.Count) return;
        string rawLabel = labels[classId];
        string lower = rawLabel.Trim().ToLowerInvariant();

        if (lower is "figure_caption" or "picture_caption" or "image_caption" or "diagram_caption" or "chart_caption" or "table_caption" or "formula_caption" or "caption")
        {
            captions.Add((normBox, score));
            return;
        }

        if (lower is "title" or "section_header" or "heading")
        {
            textRegions.Add((normBox, score, IsTitle: true));
            return;
        }

        if (lower is "plain text" or "text" or "paragraph" or "list_item" or "table_footnote" or "abandon")
        {
            textRegions.Add((normBox, score, IsTitle: false));
            return;
        }

        // Open category mapping (no allowlist): maps all standard layout classes and falls back to Region for any custom model class.
        FigureCategory category = lower switch
        {
            "figure" or "picture" or "image" or "photo" or "illustration" or "graphic" => FigureCategory.Figure,
            "diagram" or "flowchart" or "schematic" or "scheme" => FigureCategory.Diagram,
            "chart" or "plot" or "graph" => FigureCategory.Chart,
            "table" => FigureCategory.Table,
            "isolate_formula" or "formula" or "equation" or "math" => FigureCategory.Formula,
            "box" or "callout" or "sidebar" or "text_box" or "frame" => FigureCategory.Box,
            "algorithm" or "listing" or "code" => FigureCategory.Algorithm,
            _ => FigureCategory.Region
        };

        figures.Add((normBox, score, category, rawLabel));
    }
}
