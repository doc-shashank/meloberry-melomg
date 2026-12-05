using System.Text;
using System.Text.RegularExpressions;
using Melomg.Application.Abstractions;
using Melomg.Domain.Common;
using Melomg.Domain.Errors;
using Melomg.Domain.Models;

namespace Melomg.Infrastructure.Onnx;

internal static partial class OnnxProtobufCodec
{
    private static readonly string[] DefaultClasses = ["figure", "diagram", "chart"];

    internal static Result<OnnxModelMetadata> TryParseOnnxModelProto(byte[] data, string fullPath, bool isBuiltIn)
    {
        using var ms = new MemoryStream(data, writable: false);
        return TryParseOnnxModelProto(ms, fullPath, isBuiltIn);
    }

    internal static Result<OnnxModelMetadata> TryParseOnnxModelProto(Stream stream, string fullPath, bool isBuiltIn)
    {
        try
        {
            if (!stream.CanSeek)
                return ModelErrors.InvalidModelFormat(fullPath, "ONNX model stream must be seekable.");

            long irVersion = 0;
            string producerName = string.Empty, domain = string.Empty, inputName = "images", outputName = "detections";
            int opsetVersion = 0, inputCount = 0, outputCount = 0, inputW = 0, inputH = 0;
            bool hasGraph = false;
            IReadOnlyList<string>? melomgClasses = null;
            IReadOnlyList<string>? namesClasses = null;

            long streamLen = stream.Length;
            while (stream.Position < streamLen)
            {
                if (!TryReadTag(stream, out int fieldNumber, out int wireType))
                    return ModelErrors.InvalidModelFormat(fullPath, "Malformed protobuf tag in ModelProto.");

                switch (fieldNumber)
                {
                    case 1 when wireType == 0:
                        if (!TryReadVarint(stream, out ulong irVal)) return ModelErrors.InvalidModelFormat(fullPath, "Truncated ir_version.");
                        irVersion = (long)irVal;
                        break;
                    case 2 when wireType == 2:
                        if (!TryReadLengthDelimitedBytes(stream, out var prodBytes)) return ModelErrors.InvalidModelFormat(fullPath, "Truncated producer_name.");
                        producerName = Encoding.UTF8.GetString(prodBytes);
                        break;
                    case 4 when wireType == 2:
                        if (!TryReadLengthDelimitedBytes(stream, out var domainBytes)) return ModelErrors.InvalidModelFormat(fullPath, "Truncated domain.");
                        domain = Encoding.UTF8.GetString(domainBytes);
                        break;
                    case 7 when wireType == 2:
                        if (!TryReadVarint(stream, out ulong graphLen) || graphLen > (ulong)(streamLen - stream.Position))
                            return ModelErrors.InvalidModelFormat(fullPath, "Truncated GraphProto.");
                        hasGraph = true;
                        long graphEnd = stream.Position + (long)graphLen;
                        if (!TryParseGraphProtoStream(stream, graphEnd, ref inputCount, ref outputCount, ref inputName, ref outputName, ref inputW, ref inputH))
                            return ModelErrors.InvalidModelFormat(fullPath, "Corrupted GraphProto structure.");
                        break;
                    case 8 when wireType == 2:
                        if (!TryReadLengthDelimitedBytes(stream, out var opsetBytes)) return ModelErrors.InvalidModelFormat(fullPath, "Truncated opset_import.");
                        opsetVersion = Math.Max(opsetVersion, ParseOpsetVersion(opsetBytes));
                        break;
                    case 14 when wireType == 2:
                        if (!TryReadLengthDelimitedBytes(stream, out var metaBytes)) return ModelErrors.InvalidModelFormat(fullPath, "Truncated metadata_props.");
                        TryReadMetadataClasses(metaBytes, ref melomgClasses, ref namesClasses);
                        break;
                    default:
                        if (!SkipField(stream, wireType))
                            return ModelErrors.InvalidModelFormat(fullPath, $"Invalid protobuf wire field {fieldNumber} (wireType {wireType}).");
                        break;
                }
            }

            string fileName = Path.GetFileName(fullPath);
            if (!isBuiltIn &&
                string.Equals(fileName, OnnxModelProfile.LegacyBuiltInModelFileName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(producerName, "melomg-onnx", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(domain, "ai.meloberry.melomg", StringComparison.OrdinalIgnoreCase))
            {
                return ModelErrors.InvalidModelFormat(
                    fullPath,
                    "Legacy placeholder 'melomg_doclayout_v1.onnx' is retired. Run 'melomg model reset' to use heuristic-fallback or install the pretrained model.");
            }

            if (irVersion <= 0 || irVersion > 100)
                return ModelErrors.InvalidModelFormat(fullPath, $"Invalid ONNX ir_version ({irVersion}).");
            if (!hasGraph || inputCount == 0 || outputCount == 0)
                return ModelErrors.InvalidModelFormat(fullPath, "ModelProto missing computation graph inputs or outputs.");

            IReadOnlyList<string>? embeddedClasses = melomgClasses ?? namesClasses;
            IReadOnlyList<string> classes = embeddedClasses is { Count: > 0 } ? embeddedClasses : [.. DefaultClasses];

            int fallbackSize = InferInputSizeFromFileName(fileName)
                ?? (string.Equals(fileName, OnnxModelProfile.PretrainedModelName, StringComparison.OrdinalIgnoreCase)
                    ? OnnxModelProfile.PretrainedInputSize
                    : OnnxModelProfile.DefaultInputSize);
            int resolvedW = inputW > 0 ? inputW : fallbackSize;
            int resolvedH = inputH > 0 ? inputH : fallbackSize;

            return new OnnxModelMetadata(
                fileName, fullPath, isBuiltIn, irVersion,
                opsetVersion > 0 ? opsetVersion : OnnxModelProfile.DefaultOpsetVersion,
                string.IsNullOrWhiteSpace(producerName) ? "onnx" : producerName,
                resolvedW, resolvedH, inputName, outputName,
                classes, embeddedClasses);
        }
        catch (Exception ex) { return ModelErrors.InvalidModelFormat(fullPath, ex.Message); }
    }

    private static bool TryParseGraphProtoStream(
        Stream stream, long graphEnd, ref int inputCount, ref int outputCount,
        ref string inputName, ref string outputName, ref int inputW, ref int inputH)
    {
        while (stream.Position < graphEnd)
        {
            if (!TryReadTag(stream, out int field, out int wire)) return false;
            switch (field)
            {
                case 11 when wire == 2:
                    if (!TryReadLengthDelimitedBytes(stream, out var inBytes, graphEnd)) return false;
                    if (TryParseValueInfo(inBytes, out var inTensorName, out var dims))
                    {
                        if (inputCount == 0)
                        {
                            inputName = inTensorName;
                            if (dims.Count >= 4 && dims[^1] > 0 && dims[^2] > 0) { inputH = (int)dims[^2]; inputW = (int)dims[^1]; }
                        }
                        inputCount++;
                    }
                    break;
                case 12 when wire == 2:
                    if (!TryReadLengthDelimitedBytes(stream, out var outBytes, graphEnd)) return false;
                    if (TryParseValueInfo(outBytes, out var outTensorName, out _))
                    {
                        if (outputCount == 0) outputName = outTensorName;
                        outputCount++;
                    }
                    break;
                default:
                    // Skips GraphProto field 5 (initializer weights) and nodes via Stream.Seek without allocating.
                    if (!SkipField(stream, wire, graphEnd)) return false;
                    break;
            }
        }
        return stream.Position == graphEnd;
    }

    private static bool TryReadTag(Stream stream, out int fieldNumber, out int wireType)
    {
        fieldNumber = 0; wireType = 0;
        if (!TryReadVarint(stream, out ulong tag) || tag == 0) return false;
        fieldNumber = (int)(tag >> 3);
        wireType = (int)(tag & 0x07);
        return fieldNumber > 0;
    }

    private static bool TryReadVarint(Stream stream, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (shift < 64)
        {
            int next = stream.ReadByte();
            if (next < 0) return false;
            byte b = (byte)next;
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static bool TryReadLengthDelimitedBytes(Stream stream, out byte[] bytes, long? limit = null)
    {
        bytes = [];
        long maxPos = limit ?? stream.Length;
        if (!TryReadVarint(stream, out ulong len) || len > (ulong)(maxPos - stream.Position) || len > int.MaxValue)
            return false;
        int count = (int)len;
        if (count == 0) return true;
        bytes = new byte[count];
        int totalRead = 0;
        while (totalRead < count)
        {
            int read = stream.Read(bytes, totalRead, count - totalRead);
            if (read <= 0) return false;
            totalRead += read;
        }
        return true;
    }

    private static bool SkipField(Stream stream, int wireType, long? limit = null)
    {
        long maxPos = limit ?? stream.Length;
        switch (wireType)
        {
            case 0:
                return TryReadVarint(stream, out _);
            case 1:
                if (stream.Position + 8 > maxPos) return false;
                stream.Seek(8, SeekOrigin.Current);
                return true;
            case 2:
                if (!TryReadVarint(stream, out ulong len) || len > (ulong)(maxPos - stream.Position))
                    return false;
                stream.Seek((long)len, SeekOrigin.Current);
                return true;
            case 5:
                if (stream.Position + 4 > maxPos) return false;
                stream.Seek(4, SeekOrigin.Current);
                return true;
            default:
                return false;
        }
    }

    private static int? InferInputSizeFromFileName(string fileName)
    {
        var match = ImgSizeFileNameRegex().Match(fileName);
        if (match.Success && int.TryParse(match.Groups[1].Value, out int size) && size >= 32 && size <= 8192)
            return size;
        return null;
    }

    [GeneratedRegex(@"imgsz(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ImgSizeFileNameRegex();

    private static bool TryParseValueInfo(ReadOnlySpan<byte> data, out string name, out List<long> dims)
    {
        name = string.Empty;
        dims = [];
        int pos = 0;
        while (pos < data.Length)
        {
            if (!TryReadTag(data, ref pos, out int field, out int wire)) return false;
            if (field == 1 && wire == 2 && TryReadLengthDelimited(data, ref pos, out var bytes))
                name = Encoding.UTF8.GetString(bytes);
            else if (field == 2 && wire == 2 && TryReadLengthDelimited(data, ref pos, out var typeBytes))
                ParseNestedShape(typeBytes, dims);
            else if (!SkipField(data, ref pos, wire)) return false;
        }
        return !string.IsNullOrWhiteSpace(name);
    }

    private static void ParseNestedShape(ReadOnlySpan<byte> typeData, List<long> dims)
    {
        int pos = 0;
        while (pos < typeData.Length && TryReadTag(typeData, ref pos, out int f1, out int w1))
        {
            if (f1 == 1 && w1 == 2 && TryReadLengthDelimited(typeData, ref pos, out var tensorBytes))
            {
                int tPos = 0;
                while (tPos < tensorBytes.Length && TryReadTag(tensorBytes, ref tPos, out int f2, out int w2))
                {
                    if (f2 == 2 && w2 == 2 && TryReadLengthDelimited(tensorBytes, ref tPos, out var shapeBytes))
                    {
                        int sPos = 0;
                        while (sPos < shapeBytes.Length && TryReadTag(shapeBytes, ref sPos, out int f3, out int w3))
                        {
                            if (f3 == 1 && w3 == 2 && TryReadLengthDelimited(shapeBytes, ref sPos, out var dimBytes))
                            {
                                int dPos = 0;
                                long dimVal = -1;
                                while (dPos < dimBytes.Length && TryReadTag(dimBytes, ref dPos, out int df, out int dw))
                                {
                                    if (df == 1 && dw == 0 && TryReadVarint(dimBytes, ref dPos, out ulong val)) dimVal = (long)val;
                                    else if (!SkipField(dimBytes, ref dPos, dw)) break;
                                }
                                dims.Add(dimVal);
                            }
                            else if (!SkipField(shapeBytes, ref sPos, w3)) return;
                        }
                    }
                    else if (!SkipField(tensorBytes, ref tPos, w2)) return;
                }
            }
            else if (!SkipField(typeData, ref pos, w1)) return;
        }
    }

    private static int ParseOpsetVersion(ReadOnlySpan<byte> data)
    {
        int pos = 0, version = 0;
        while (pos < data.Length && TryReadTag(data, ref pos, out int field, out int wire))
        {
            if (field == 2 && wire == 0 && TryReadVarint(data, ref pos, out ulong val)) version = (int)val;
            else if (!SkipField(data, ref pos, wire)) break;
        }
        return version;
    }

    private static void TryReadMetadataClasses(
        ReadOnlySpan<byte> data,
        ref IReadOnlyList<string>? melomgClasses,
        ref IReadOnlyList<string>? namesClasses)
    {
        int pos = 0;
        string key = string.Empty, value = string.Empty;
        while (pos < data.Length && TryReadTag(data, ref pos, out int field, out int wire))
        {
            if (field == 1 && wire == 2 && TryReadLengthDelimited(data, ref pos, out var k)) key = Encoding.UTF8.GetString(k);
            else if (field == 2 && wire == 2 && TryReadLengthDelimited(data, ref pos, out var v)) value = Encoding.UTF8.GetString(v);
            else if (!SkipField(data, ref pos, wire)) return;
        }

        if (NativeOnnxRuntimeSessionHost.TryParseClassNamesEntry(key, value) is { Count: > 0 } parsed)
        {
            if (string.Equals(key, "melomg_classes", StringComparison.OrdinalIgnoreCase))
                melomgClasses = parsed;
            else if (string.Equals(key, "names", StringComparison.OrdinalIgnoreCase))
                namesClasses = parsed;
        }
    }

    private static bool TryReadTag(ReadOnlySpan<byte> data, ref int pos, out int fieldNumber, out int wireType)
    {
        fieldNumber = 0; wireType = 0;
        if (!TryReadVarint(data, ref pos, out ulong tag) || tag == 0) return false;
        fieldNumber = (int)(tag >> 3);
        wireType = (int)(tag & 0x07);
        return fieldNumber > 0;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < data.Length && shift < 64)
        {
            byte b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static bool TryReadLengthDelimited(ReadOnlySpan<byte> data, ref int pos, out ReadOnlySpan<byte> slice)
    {
        slice = default;
        if (!TryReadVarint(data, ref pos, out ulong len) || len > (ulong)(data.Length - pos)) return false;
        slice = data.Slice(pos, (int)len);
        pos += (int)len;
        return true;
    }

    private static bool SkipField(ReadOnlySpan<byte> data, ref int pos, int wireType) => wireType switch
    {
        0 => TryReadVarint(data, ref pos, out _),
        1 when pos + 8 <= data.Length => (pos += 8) >= 0,
        2 => TryReadLengthDelimited(data, ref pos, out _),
        5 when pos + 4 <= data.Length => (pos += 4) >= 0,
        _ => false
    };

    internal static byte[] BuildCompactDocLayoutOnnxModel(
        int inputWidth = OnnxModelProfile.DefaultInputSize,
        int inputHeight = OnnxModelProfile.DefaultInputSize,
        int opsetVersion = OnnxModelProfile.DefaultOpsetVersion)
    {
        var convNode = EncodeNodeProto("conv_layout", "Conv", ["images", "conv_w"], ["conv_out"]);
        var sigNode = EncodeNodeProto("sigmoid_score", "Sigmoid", ["conv_out"], ["detections"]);
        float[] weights =
        [
            1.45f, 0.25f, 0.25f, 0.25f, 1.30f, 0.30f, -0.35f, 0.20f, 0.45f,
            0.25f, 1.45f, 0.25f, 0.30f, 1.30f, 0.25f, 0.15f, -0.35f, 0.35f,
            0.25f, 0.25f, 1.45f, 0.25f, 0.30f, 1.30f, 0.30f, 0.25f, -0.35f
        ];
        var weightTensor = EncodeFloatTensorProto("conv_w", [3, 3, 1, 3], weights);

        using var graphMs = new MemoryStream();
        WriteLengthField(graphMs, 1, convNode);
        WriteLengthField(graphMs, 1, sigNode);
        WriteStringField(graphMs, 2, "melomg_doclayout_v1");
        WriteLengthField(graphMs, 5, weightTensor);
        WriteLengthField(graphMs, 11, EncodeValueInfoProto("images", 1, [1, 3, inputHeight, inputWidth]));
        WriteLengthField(graphMs, 12, EncodeValueInfoProto("detections", 1, [1, 64, 6]));

        using var opsetMs = new MemoryStream();
        WriteStringField(opsetMs, 1, "");
        WriteVarintField(opsetMs, 2, (ulong)opsetVersion);

        using var metaMs = new MemoryStream();
        WriteStringField(metaMs, 1, "melomg_classes");
        WriteStringField(metaMs, 2, "figure,diagram,chart");

        using var modelMs = new MemoryStream();
        WriteVarintField(modelMs, 1, 9);
        WriteStringField(modelMs, 2, "melomg-onnx");
        WriteStringField(modelMs, 3, MelomgVersion.Resolve(typeof(OnnxProtobufCodec).Assembly));
        WriteStringField(modelMs, 4, "ai.meloberry.melomg");
        WriteVarintField(modelMs, 5, 1);
        WriteStringField(modelMs, 6, "Hybrid PDF figure layout detection ONNX model");
        WriteLengthField(modelMs, 7, graphMs.ToArray());
        WriteLengthField(modelMs, 8, opsetMs.ToArray());
        WriteLengthField(modelMs, 14, metaMs.ToArray());
        return modelMs.ToArray();
    }

    private static byte[] EncodeNodeProto(string name, string opType, string[] inputs, string[] outputs)
    {
        using var ms = new MemoryStream();
        foreach (var inp in inputs) WriteStringField(ms, 1, inp);
        foreach (var outp in outputs) WriteStringField(ms, 2, outp);
        WriteStringField(ms, 3, name);
        WriteStringField(ms, 4, opType);
        return ms.ToArray();
    }

    private static byte[] EncodeFloatTensorProto(string name, long[] dims, float[] values)
    {
        using var ms = new MemoryStream();
        foreach (var d in dims) WriteVarintField(ms, 1, (ulong)d);
        WriteVarintField(ms, 2, 1);
        WriteStringField(ms, 8, name);
        var raw = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, raw, 0, raw.Length);
        WriteLengthField(ms, 9, raw);
        return ms.ToArray();
    }

    private static byte[] EncodeValueInfoProto(string name, int elemType, long[] shapeDims)
    {
        using var shapeMs = new MemoryStream();
        foreach (var dim in shapeDims)
        {
            using var dimMs = new MemoryStream();
            WriteVarintField(dimMs, 1, (ulong)dim);
            WriteLengthField(shapeMs, 1, dimMs.ToArray());
        }
        using var tensorTypeMs = new MemoryStream();
        WriteVarintField(tensorTypeMs, 1, (ulong)elemType);
        WriteLengthField(tensorTypeMs, 2, shapeMs.ToArray());
        using var typeMs = new MemoryStream();
        WriteLengthField(typeMs, 1, tensorTypeMs.ToArray());
        using var viMs = new MemoryStream();
        WriteStringField(viMs, 1, name);
        WriteLengthField(viMs, 2, typeMs.ToArray());
        return viMs.ToArray();
    }

    private static void WriteVarintField(Stream s, int fn, ulong v) { WriteVarint(s, (ulong)((fn << 3) | 0)); WriteVarint(s, v); }
    private static void WriteStringField(Stream s, int fn, string v) => WriteLengthField(s, fn, Encoding.UTF8.GetBytes(v));
    private static void WriteLengthField(Stream s, int fn, byte[] payload)
    {
        WriteVarint(s, (ulong)((fn << 3) | 2));
        WriteVarint(s, (ulong)payload.Length);
        s.Write(payload, 0, payload.Length);
    }

    private static void WriteVarint(Stream s, ulong value)
    {
        while (value >= 0x80) { s.WriteByte((byte)((value & 0x7F) | 0x80)); value >>= 7; }
        s.WriteByte((byte)value);
    }
}
