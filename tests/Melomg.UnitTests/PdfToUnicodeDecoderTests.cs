using System.IO.Compression;
using System.Text;
using Melomg.Domain.Documents;
using Melomg.Infrastructure.Kernel;
using Melomg.Infrastructure.Models;
using Melomg.Infrastructure.PdfAnalysis;
using Xunit;

namespace Melomg.UnitTests;

public sealed class PdfToUnicodeDecoderTests
{
    [Fact]
    public void ParseToUnicodeCMap_DecodesBfCharAndBfRange_BothArrayAndScalar()
    {
        const string cmapText = """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            2 beginbfchar
            <0041> <0046>
            <0042> <00690067>
            endbfchar
            2 beginbfrange
            <0010> <0012> <0031>
            <0020> <0022> [<0058> <0059> <005A>]
            endbfrange
            endcmap
            """;

        var map = PdfToUnicodeDecoder.ParseToUnicodeCMap(cmapText);

        Assert.Contains(2, map.SourceByteLengths);
        Assert.True(map.TryDecodeHex("00410042001000110012002000210022", out string decoded));
        Assert.Equal("Fig123XYZ", decoded);
    }

    [Fact]
    public void MapLiteralBytes_DecodesTwoByteCidLiteralStrings_WithoutLeakingNulls()
    {
        const string cmapText = """
            begincmap
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            4 beginbfchar
            <0001> <0046>
            <0002> <0069>
            <0003> <0067>
            <0041> <002E>
            endbfchar
            endcmap
            """;

        var map = PdfToUnicodeDecoder.ParseToUnicodeCMap(cmapText);
        // Raw literal bytes representing 2-byte CIDs: 0x0001 ('F'), 0x0002 ('i'), 0x0003 ('g'), 0x0041 ('.')
        string rawLiteral = "\u0000\u0001\u0000\u0002\u0000\u0003\u0000\u0041";

        string decoded = map.MapLiteralBytes(rawLiteral);
        Assert.Equal("Fig.", decoded);
        Assert.DoesNotContain('\0', decoded);
    }

    [Fact]
    public void TryDecodeHex_HandlesMixedOneAndTwoByteCodes_WhenLengthIsMultipleOfFour()
    {
        // Mixed-width CMap: 1-byte codes <00>-<7F> and 2-byte CID codes <8140>-<9FFC>
        const string cmapText = """
            begincmap
            2 begincodespacerange
            <00> <7F>
            <8140> <9FFC>
            endcodespacerange
            2 beginbfchar
            <8140> <0046>
            <8141> <0069>
            endbfchar
            endcmap
            """;

        var map = PdfToUnicodeDecoder.ParseToUnicodeCMap(cmapText);

        // Sequence: <8140> (2B -> 'F'), <8141> (2B -> 'i'), <67> (1B ASCII -> 'g'), <2E> (1B ASCII -> '.')
        // Total hex digits = 4 + 4 + 2 + 2 = 12 (a multiple of 4!)
        Assert.True(map.TryDecodeHex("81408141672E", out string decoded));
        Assert.Equal("Fig.", decoded);
    }

    [Fact]
    public void TryDecodeHex_PadsOddLengthHexWithTrailingZero_PerPdfSpec()
    {
        const string cmapText = """
            begincmap
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            2 beginbfchar
            <0041> <0046>
            <0050> <0069>
            endbfchar
            endcmap
            """;

        var map = PdfToUnicodeDecoder.ParseToUnicodeCMap(cmapText);

        // Odd-length hex "0041005" -> padded with trailing '0' to "00410050" -> <0041> ('F') + <0050> ('i')
        Assert.True(map.TryDecodeHex("0041005", out string decoded));
        Assert.Equal("Fi", decoded);
    }

    [Fact]
    public async Task HybridPdfEngine_DecodesTwoByteCidLiteralCaptionInPdfContentStream()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg-cmap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var opts = new MelomgStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var onnx = new OnnxProtobufEngine();
            var renderer = new PdfiumPageRenderer();
            var engine = new HybridOnnxPdfIngestionEngine(onnx, renderer);

            string pdfPath = Path.Combine(tempRoot, "cid_literal.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildPdfWithTwoByteCidLiteralCaption());

            var profile = await onnx.GetBuiltInDefaultProfileAsync();
            var analysis = await engine.AnalyzePdfAsync(pdfPath, profile);
            Assert.True(analysis.IsSuccess, analysis.Error?.Description);

            var fig = Assert.Single(analysis.Value.Candidates);
            Assert.Equal("Fig. 4.2", fig.Label);
            Assert.Contains("Fig. 4.2", fig.Caption);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] BuildPdfWithTwoByteCidLiteralCaption()
    {
        byte[] rgb = new byte[12 * 12 * 3];
        for (int i = 0; i < rgb.Length; i += 3)
        {
            rgb[i] = 35;
            rgb[i + 1] = 110;
            rgb[i + 2] = 185;
        }
        using var zMs = new MemoryStream();
        using (var z = new ZLibStream(zMs, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(rgb, 0, rgb.Length);
        byte[] imgBytes = zMs.ToArray();

        // Caption encoded as 2-byte CID octal escapes inside a PDF literal string:
        // <0001>='F', <0002>='i', <0003>='g', <0004>='.', <0005>=' ', <0006>='4', <0007>='2'
        byte[] content = Encoding.Latin1.GetBytes(
            "q 240 0 0 160 80 420 cm /Im1 Do Q\n" +
            "BT /F1 11 Tf 80 395 Td (\\000\\001\\000\\002\\000\\003\\000\\004\\000\\005\\000\\006\\000\\004\\000\\007) Tj ET\n");

        byte[] cmapBytes = Encoding.Latin1.GetBytes(
            "begincmap\n" +
            "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n" +
            "7 beginbfchar\n" +
            "<0001> <0046>\n" +
            "<0002> <0069>\n" +
            "<0003> <0067>\n" +
            "<0004> <002E>\n" +
            "<0005> <0020>\n" +
            "<0006> <0034>\n" +
            "<0007> <0032>\n" +
            "endbfchar\n" +
            "endcmap\n");

        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }

        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im1 5 0 R >> /Font << /F1 6 0 R >> >> /Contents 4 0 R >>\nendobj\n");
        Obj(4); W($"<< /Length {content.Length} >>\nstream\n"); pdf.Write(content); W("\nendstream\nendobj\n");
        Obj(5); W($"<< /Type /XObject /Subtype /Image /Width 12 /Height 12 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {imgBytes.Length} >>\nstream\n"); pdf.Write(imgBytes); W("\nendstream\nendobj\n");
        Obj(6); W("<< /Type /Font /Subtype /Type0 /ToUnicode 7 0 R >>\nendobj\n");
        Obj(7); W($"<< /Length {cmapBytes.Length} >>\nstream\n"); pdf.Write(cmapBytes); W("\nendstream\nendobj\n");

        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}
