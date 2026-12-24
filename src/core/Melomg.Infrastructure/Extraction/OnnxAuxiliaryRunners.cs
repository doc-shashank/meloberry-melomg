using Melomg.Application.Extraction;
using Melomg.Application.Kernel;
using Melomg.Application.Models;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Models;
using Melomg.Infrastructure.Documents;
using Melomg.Infrastructure.Models;

namespace Melomg.Infrastructure.Extraction;

/// <summary>
/// Tier-2 optional ONNX segmentation runner (e.g., MobileSAM / foreground mask ONNX models)
/// that produces exact foreground silhouette polygons when a <see cref="ModelRole.Segmentation"/> slot is configured.
/// </summary>
public sealed class OnnxSegmentationRunner(
    IModelSettingsRepository settingsRepository,
    IOnnxRuntimeManager runtimeManager,
    NativeOnnxRuntimeSessionHost sessionHost) : IFigureContourSegmenter
{
    public async Task<IReadOnlyList<PdfPoint>?> TrySegmentFigureContourAsync(
        RenderedRgbBitmap bitmap,
        CancellationToken cancellationToken = default)
    {
        var slot = await settingsRepository.GetModelSlotAsync(ModelRole.Segmentation, cancellationToken);
        if (slot is null || !slot.Enabled || string.IsNullOrWhiteSpace(slot.ModelPath) || !File.Exists(slot.ModelPath))
            return null;

        var rtStatus = await runtimeManager.GetStatusAsync(cancellationToken);
        if (!rtStatus.IsInstalled)
            return null;

        int inW = slot.InputWidth > 0 ? slot.InputWidth : 512;
        int inH = slot.InputHeight > 0 ? slot.InputHeight : 512;
        var (tensor, _, _, _) = YoloLayoutDecoder.LetterboxRgbToNchwFloat(bitmap.RgbPixels, bitmap.Width, bitmap.Height, inW, inH);

        if (!sessionHost.TryRunSingleImageModel(
            rtStatus.RuntimeDirectory, rtStatus.InstalledProvider, slot.ModelPath,
            tensor, inW, inH, out var outData, out var outDims, out _))
        {
            return null;
        }

        int maskH = outDims.Length >= 2 ? outDims[^2] : 0;
        int maskW = outDims.Length >= 1 ? outDims[^1] : 0;
        if (maskW < 4 || maskH < 4 || outData.Length < maskW * maskH)
            return null;

        float thresh = (float)Math.Clamp(slot.ConfidenceThreshold, 0.05, 0.95);
        var binary = new bool[maskW * maskH];
        for (int i = 0; i < binary.Length; i++)
        {
            float v = outData[i];
            float prob = (v < 0f || v > 1f) ? (1f / (1f + MathF.Exp(-v))) : v;
            binary[i] = prob >= thresh;
        }

        var rawContour = PixelContourExtractor.TraceOuterContour(binary, maskW, maskH, rdpEpsilon: 1.5, maxVertices: 64);
        if (rawContour.Count < 3)
            return null;

        double sx = bitmap.Width / (double)maskW;
        double sy = bitmap.Height / (double)maskH;
        return rawContour
            .Select(p => new PdfPoint(
                Math.Round(Math.Clamp(p.X * sx, 0, bitmap.Width), 2),
                Math.Round(Math.Clamp(p.Y * sy, 0, bitmap.Height), 2)))
            .ToList();
    }
}

/// <summary>
/// Tier-2 optional ONNX bitmap text detector (e.g., PP-OCRv5 Mobile Det / DBNet)
/// detecting rotated text-label polygons inside rasterized or flattened diagrams.
/// </summary>
public sealed class OnnxTextBoxDetector(
    IModelSettingsRepository settingsRepository,
    IOnnxRuntimeManager runtimeManager,
    NativeOnnxRuntimeSessionHost sessionHost) : IBitmapTextBoxDetector
{
    public async Task<IReadOnlyList<DetectedTextLabel>> DetectBitmapLabelsAsync(
        RenderedRgbBitmap bitmap,
        BoundingBox cropBoxPts,
        CancellationToken cancellationToken = default)
    {
        var slot = await settingsRepository.GetModelSlotAsync(ModelRole.TextDetection, cancellationToken);
        if (slot is null || !slot.Enabled || string.IsNullOrWhiteSpace(slot.ModelPath) || !File.Exists(slot.ModelPath))
            return [];

        var rtStatus = await runtimeManager.GetStatusAsync(cancellationToken);
        if (!rtStatus.IsInstalled)
            return [];

        int inW = slot.InputWidth > 0 ? slot.InputWidth : 640;
        int inH = slot.InputHeight > 0 ? slot.InputHeight : 640;
        var (tensor, scale, padX, padY) = YoloLayoutDecoder.LetterboxRgbToNchwFloat(bitmap.RgbPixels, bitmap.Width, bitmap.Height, inW, inH);

        if (!sessionHost.TryRunSingleImageModel(
            rtStatus.RuntimeDirectory, rtStatus.InstalledProvider, slot.ModelPath,
            tensor, inW, inH, out var outData, out var outDims, out _))
        {
            return [];
        }

        int mapH = outDims.Length >= 2 ? outDims[^2] : 0;
        int mapW = outDims.Length >= 1 ? outDims[^1] : 0;
        if (mapW < 8 || mapH < 8 || outData.Length < mapW * mapH)
            return [];

        return ExtractBoxesFromProbabilityMap(
            outData, mapW, mapH, (float)Math.Clamp(slot.ConfidenceThreshold, 0.10, 0.95),
            inW, inH, scale, padX, padY, bitmap.Width, bitmap.Height, cropBoxPts);
    }

    internal static IReadOnlyList<DetectedTextLabel> ExtractBoxesFromProbabilityMap(
        float[] probMap,
        int mapW,
        int mapH,
        float threshold,
        int inputW,
        int inputH,
        float scale,
        float padX,
        float padY,
        int bmpW,
        int bmpH,
        BoundingBox cropBoxPts)
    {
        var visited = new bool[mapW * mapH];
        var queue = new Queue<int>();
        var results = new List<DetectedTextLabel>();
        double ptPerPxX = cropBoxPts.Width / Math.Max(1, bmpW);
        double ptPerPxY = cropBoxPts.Height / Math.Max(1, bmpH);
        double mapToInX = inputW / (double)mapW;
        double mapToInY = inputH / (double)mapH;

        int labelSeq = 1;
        for (int y = 0; y < mapH; y++)
        {
            for (int x = 0; x < mapW; x++)
            {
                int start = y * mapW + x;
                if (visited[start] || probMap[start] < threshold) continue;

                visited[start] = true;
                queue.Enqueue(start);
                int minX = x, maxX = x, minY = y, maxY = y, count = 0;
                var componentPts = new List<(double X, double Y)>();

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    int cx = cur % mapW, cy = cur / mapW;
                    minX = Math.Min(minX, cx); maxX = Math.Max(maxX, cx);
                    minY = Math.Min(minY, cy); maxY = Math.Max(maxY, cy);
                    componentPts.Add((cx + 0.5, cy + 0.5));
                    count++;

                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = cy + dy;
                        if (ny < 0 || ny >= mapH) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx;
                            if (nx < 0 || nx >= mapW) continue;
                            int nIdx = ny * mapW + nx;
                            if (!visited[nIdx] && probMap[nIdx] >= threshold)
                            {
                                visited[nIdx] = true;
                                queue.Enqueue(nIdx);
                            }
                        }
                    }
                }

                if (count < 4) continue;

                // Map back from DBNet prob map -> letterbox input -> bitmap px -> PDF points
                double px1 = Math.Clamp(((minX * mapToInX) - padX) / Math.Max(1e-6, scale), 0, bmpW);
                double py1 = Math.Clamp(((minY * mapToInY) - padY) / Math.Max(1e-6, scale), 0, bmpH);
                double px2 = Math.Clamp((((maxX + 1) * mapToInX) - padX) / Math.Max(1e-6, scale), px1 + 1, bmpW);
                double py2 = Math.Clamp((((maxY + 1) * mapToInY) - padY) / Math.Max(1e-6, scale), py1 + 1, bmpH);

                double bwPx = px2 - px1;
                double bhPx = py2 - py1;
                if (bwPx < 4 || bhPx < 4) continue;

                double bx = cropBoxPts.X + px1 * ptPerPxX;
                double by = cropBoxPts.Y + py1 * ptPerPxY;
                double bw = bwPx * ptPerPxX;
                double bh = bhPx * ptPerPxY;

                // Fit an oriented quad in PDF points for rotated/skewed bitmap labels
                IReadOnlyList<PdfPoint>? quadPts = null;
                var fitted = PixelContourExtractor.FitOrientedQuad(componentPts);
                if (fitted is { Count: 4 })
                {
                    var mapped = fitted.Select(pt =>
                    {
                        double mxPx = Math.Clamp(((pt.X * mapToInX) - padX) / Math.Max(1e-6, scale), 0, bmpW);
                        double myPx = Math.Clamp(((pt.Y * mapToInY) - padY) / Math.Max(1e-6, scale), 0, bmpH);
                        return new PdfPoint(
                            Math.Round(cropBoxPts.X + mxPx * ptPerPxX, 2),
                            Math.Round(cropBoxPts.Y + myPx * ptPerPxY, 2));
                    }).ToList();
                    var q = new PdfQuad(mapped[0], mapped[1], mapped[2], mapped[3]);
                    if (!q.IsAxisAligned())
                        quadPts = mapped;
                }

                results.Add(new DetectedTextLabel(
                    new BoundingBox(Math.Round(bx, 2), Math.Round(by, 2), Math.Round(Math.Max(1, bw), 2), Math.Round(Math.Max(1, bh), 2)),
                    $"BitmapLabel_{labelSeq++}",
                    Math.Round(Math.Max(6.0, bh * 0.85), 2),
                    quadPts));
            }
        }

        return results;
    }
}
