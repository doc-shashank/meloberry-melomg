using System.Text;
using Melomg.Domain.Models;

namespace Melomg.UnitTests;

internal static class TestOnnxModelBuilder
{
    public static byte[] BuildSyntheticOnnxModel(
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
        WriteStringField(graphMs, 2, "test_doclayout");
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
        WriteStringField(modelMs, 2, "melomg-test");
        WriteStringField(modelMs, 3, "0.1.0");
        WriteStringField(modelMs, 4, "ai.meloberry.test");
        WriteVarintField(modelMs, 5, 1);
        WriteStringField(modelMs, 6, "Test ONNX layout model");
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
