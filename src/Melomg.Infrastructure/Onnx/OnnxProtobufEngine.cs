using Melomg.Application.Abstractions;
using Melomg.Domain.Common;
using Melomg.Domain.Documents;
using Melomg.Domain.Errors;
using Melomg.Domain.Models;

namespace Melomg.Infrastructure.Onnx;

public sealed record OnnxRawDetection(
    double NormX, double NormY, double NormWidth, double NormHeight, double Confidence, FigureCategory Category);

/// <summary>
/// Pure-.NET ONNX protobuf binary inspector, built-in model provider, and tensor layout detector.
/// </summary>
public sealed class OnnxProtobufEngine(MelomgStorageOptions options) : IOnnxModelInspector
{
    private readonly SemaphoreSlim _initLock = new(1, 1);

    public async Task<OnnxModelProfile> GetBuiltInDefaultProfileAsync(CancellationToken cancellationToken = default)
    {
        await EnsureBuiltInModelExistsAsync(cancellationToken);
        return OnnxModelProfile.CreateDefault(options.BuiltInModelPath);
    }

    public async Task<Result<OnnxModelMetadata>> InspectAndValidateModelAsync(string modelPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) return ModelErrors.NotFound(string.Empty);
        var fullPath = Path.GetFullPath(modelPath.Trim());
        if (!File.Exists(fullPath)) return ModelErrors.NotFound(fullPath);

        byte[] bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken);
        if (bytes.Length < 12)
            return ModelErrors.InvalidModelFormat(fullPath, "File is too small to be a valid ONNX protobuf model.");

        return OnnxProtobufCodec.TryParseOnnxModelProto(
            bytes,
            fullPath,
            string.Equals(fullPath, Path.GetFullPath(options.BuiltInModelPath), StringComparison.OrdinalIgnoreCase));
    }

    public async Task EnsureBuiltInModelExistsAsync(CancellationToken cancellationToken = default)
    {
        if (await IsValidBuiltInModelOnDiskAsync(cancellationToken))
            return;

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (await IsValidBuiltInModelOnDiskAsync(cancellationToken))
                return;

            Directory.CreateDirectory(options.ModelsDirectory);
            string tempModelPath = Path.Combine(
                options.ModelsDirectory,
                $".{Path.GetFileName(options.BuiltInModelPath)}.{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllBytesAsync(tempModelPath, OnnxProtobufCodec.BuildCompactDocLayoutOnnxModel(), cancellationToken);
                try
                {
                    File.Move(tempModelPath, options.BuiltInModelPath, overwrite: true);
                }
                catch (IOException) when (File.Exists(options.BuiltInModelPath))
                {
                    // Another concurrent process wrote the built-in model simultaneously.
                }
            }
            finally
            {
                try { if (File.Exists(tempModelPath)) File.Delete(tempModelPath); } catch { }
            }
        }
        finally { _initLock.Release(); }
    }

    private async Task<bool> IsValidBuiltInModelOnDiskAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(options.BuiltInModelPath)) return false;
            byte[] existingBytes = await File.ReadAllBytesAsync(options.BuiltInModelPath, cancellationToken);
            return OnnxProtobufCodec.TryParseOnnxModelProto(existingBytes, options.BuiltInModelPath, true).IsSuccess;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public IReadOnlyList<OnnxRawDetection> RunLayoutInference(
        float[] tensorChw, int gridW, int gridH, double confidenceThreshold, double iouThreshold)
    {
        int planeSize = gridW * gridH;
        if (tensorChw.Length < planeSize * 3) return [];

        var imageEnergy = new float[planeSize];
        var vectorEnergy = new float[planeSize];
        var textCueEnergy = new float[planeSize];

        for (int y = 0; y < gridH; y++)
        {
            for (int x = 0; x < gridW; x++)
            {
                int idx = y * gridW + x;
                float n0 = 0f, n1 = 0f;
                int count = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= gridH) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = x + dx;
                        if (nx < 0 || nx >= gridW) continue;
                        int nIdx = ny * gridW + nx;
                        n0 += tensorChw[nIdx];
                        n1 += tensorChw[planeSize + nIdx];
                        count++;
                    }
                }

                float avg0 = count > 0 ? n0 / count : 0f;
                float avg1 = count > 0 ? n1 / count : 0f;
                imageEnergy[idx] = Sigmoid(tensorChw[idx] * 1.45f + avg0 * 0.25f - 0.35f);
                vectorEnergy[idx] = Sigmoid(tensorChw[planeSize + idx] * 1.30f + avg1 * 0.30f - 0.35f);
                textCueEnergy[idx] = tensorChw[2 * planeSize + idx];
            }
        }

        var active = new bool[planeSize];
        for (int i = 0; i < planeSize; i++)
            active[i] = Math.Max(imageEnergy[i], vectorEnergy[i]) >= 0.48f;

        var visited = new bool[planeSize];
        var rawCandidates = new List<OnnxRawDetection>();
        var queue = new Queue<int>();

        for (int y = 0; y < gridH; y++)
        {
            for (int x = 0; x < gridW; x++)
            {
                int start = y * gridW + x;
                if (!active[start] || visited[start]) continue;

                int minX = x, maxX = x, minY = y, maxY = y, cellCount = 0;
                float sumImg = 0, sumVec = 0, sumCue = 0, maxAct = 0;
                visited[start] = true;
                queue.Enqueue(start);

                while (queue.Count > 0)
                {
                    int curr = queue.Dequeue();
                    int cx = curr % gridW, cy = curr / gridW;
                    minX = Math.Min(minX, cx); maxX = Math.Max(maxX, cx);
                    minY = Math.Min(minY, cy); maxY = Math.Max(maxY, cy);
                    sumImg += tensorChw[curr];
                    sumVec += tensorChw[planeSize + curr];
                    sumCue += textCueEnergy[curr];
                    maxAct = Math.Max(maxAct, Math.Max(imageEnergy[curr], vectorEnergy[curr]));
                    cellCount++;

                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = cy + dy;
                        if (ny < 0 || ny >= gridH) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx;
                            if (nx < 0 || nx >= gridW) continue;
                            int nIdx = ny * gridW + nx;
                            if (active[nIdx] && !visited[nIdx]) { visited[nIdx] = true; queue.Enqueue(nIdx); }
                        }
                    }
                }

                double normW = (maxX - minX + 1) / (double)gridW, normH = (maxY - minY + 1) / (double)gridH;
                if (normW < 0.04 || normH < 0.03) continue;

                float meanImg = sumImg / cellCount, meanVec = sumVec / cellCount, meanCue = sumCue / cellCount;
                double confidence = Math.Clamp(0.55 * maxAct + 0.30 * Math.Clamp(meanImg + meanVec, 0f, 1.2f) + 0.15 * Math.Clamp(meanCue, 0f, 1f), 0.0, 0.99);
                if (confidence < confidenceThreshold) continue;

                if (meanCue > 0.55f && meanImg < 0.2f && normW > 0.45 && normH < 0.35) continue;

                FigureCategory category =
                    meanImg >= meanVec && meanImg > 0.2f ? FigureCategory.Figure :
                    meanVec > 0.45f ? (normW / Math.Max(normH, 0.01) > 1.35 ? FigureCategory.Chart : FigureCategory.Diagram) :
                    FigureCategory.Figure;

                rawCandidates.Add(new OnnxRawDetection(minX / (double)gridW, minY / (double)gridH, normW, normH, Math.Round(confidence, 4), category));
            }
        }

        var kept = new List<OnnxRawDetection>();
        foreach (var cand in rawCandidates.OrderByDescending(d => d.Confidence))
        {
            var candBox = new BoundingBox(cand.NormX, cand.NormY, cand.NormWidth, cand.NormHeight);
            if (!kept.Any(e => candBox.ComputeIoU(new BoundingBox(e.NormX, e.NormY, e.NormWidth, e.NormHeight)) > iouThreshold))
                kept.Add(cand);
        }
        return kept;
    }

    private static float Sigmoid(float x) => 1f / (1f + MathF.Exp(-x));

    public static byte[] BuildCompactDocLayoutOnnxModel(
        int inputWidth = OnnxModelProfile.DefaultInputSize,
        int inputHeight = OnnxModelProfile.DefaultInputSize,
        int opsetVersion = OnnxModelProfile.DefaultOpsetVersion) =>
        OnnxProtobufCodec.BuildCompactDocLayoutOnnxModel(inputWidth, inputHeight, opsetVersion);
}
