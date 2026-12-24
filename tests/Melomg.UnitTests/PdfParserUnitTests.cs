using System.Text;
using Melomg.Infrastructure.PdfAnalysis;
using Xunit;

namespace Melomg.UnitTests;

public sealed class PdfParserUnitTests
{
    [Fact]
    public void BuildPdfDocumentIndex_NormalizesInvertedMediaBoxAndCropBox()
    {
        byte[] pdfBytes = BuildMinimalPdf(
            catalogBody: "<< /Type /Catalog /Pages 2 0 R >>",
            pagesBody: "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [612 792 0 0] >>",
            extraObjects:
            [
                (3, "<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>", null),
                (4, "<< /Type /Page /Parent 2 0 R /CropBox [500 700 100 100] /Contents 5 0 R >>", null),
                (5, "<< /Length 0 >>", [])
            ]);

        var indexResult = PdfObjectScanner.BuildPdfDocumentIndex(pdfBytes, "inverted_boxes.pdf");
        Assert.True(indexResult.IsSuccess, indexResult.Error?.Description);
        var index = indexResult.Value;

        Assert.Equal([0.0, 0.0, 612.0, 792.0], index.DefaultMediaBox);

        var page1 = PdfContentStreamParser.ParseSinglePageScene(pdfBytes, index, 3, 1, "inverted_boxes.pdf");
        Assert.True(page1.IsSuccess, page1.Error?.Description);
        Assert.Equal(612.0, page1.Value.PageInfo.WidthPts);
        Assert.Equal(792.0, page1.Value.PageInfo.HeightPts);

        var page2 = PdfContentStreamParser.ParseSinglePageScene(pdfBytes, index, 4, 2, "inverted_boxes.pdf");
        Assert.True(page2.IsSuccess, page2.Error?.Description);
        Assert.Equal(400.0, page2.Value.PageInfo.WidthPts);
        Assert.Equal(600.0, page2.Value.PageInfo.HeightPts);
    }

    [Fact]
    public void ResolveSubDictionary_HandlesHexStringsBeforeClosingAngles_AndNestedParens()
    {
        var objects = new Dictionary<int, PdfObjectEntry>
        {
            [10] = new(10, "<< /Subtype /Type1 /BaseFont /Helvetica >>", -1, 0)
        };

        const string parentDict =
            "<< /Info << /ID <AABB>>> /Meta << /Title (<<nested \\) token>>) /Nested << /K 99 >> >> /Font << /F1 10 0 R >> >>";

        string? infoDict = PdfObjectScanner.ResolveSubDictionary(parentDict, "/Info", objects);
        Assert.Equal("<< /ID <AABB>>>", infoDict);

        string? metaDict = PdfObjectScanner.ResolveSubDictionary(parentDict, "/Meta", objects);
        Assert.Equal("<< /Title (<<nested \\) token>>) /Nested << /K 99 >> >>", metaDict);

        string? fontDict = PdfObjectScanner.ResolveSubDictionary(parentDict, "/Font", objects);
        Assert.Equal("<< /F1 10 0 R >>", fontDict);

        string? resolvedFont = PdfObjectScanner.ResolveSubDictionary(fontDict!, "/F1", objects);
        Assert.Equal("<< /Subtype /Type1 /BaseFont /Helvetica >>", resolvedFont);
    }

    [Fact]
    public void ParsePageContentStream_RestoresFontSizeLeadingAndCtmOnGraphicsStatePop()
    {
        byte[] cmapBytes = Encoding.Latin1.GetBytes(
            "begincmap\n" +
            "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" +
            "2 beginbfchar\n" +
            "<41> <0046>\n" +
            "<42> <0069>\n" +
            "endbfchar\n" +
            "endcmap\n");

        byte[] content = Encoding.Latin1.GetBytes(
            "BT\n" +
            "/F1 12 Tf\n" +
            "18 TL\n" +
            "100 200 Td\n" +
            "q\n" +
            "2 0 0 2 50 50 cm\n" +
            "/F2 6 Tf\n" +
            "8 TL\n" +
            "(Inner) Tj\n" +
            "T*\n" +
            "(Inner2) Tj\n" +
            "Q\n" +
            "T*\n" +
            "<4142> Tj\n" +
            "ET\n");

        byte[] pdfBytes = BuildMinimalPdf(
            catalogBody: "<< /Type /Catalog /Pages 2 0 R >>",
            pagesBody: "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>",
            extraObjects:
            [
                (3, "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R /F2 7 0 R >> >> /Contents 4 0 R >>", null),
                (4, $"<< /Length {content.Length} >>", content),
                (5, "<< /Type /Font /Subtype /Type0 /ToUnicode 6 0 R >>", null),
                (6, $"<< /Length {cmapBytes.Length} >>", cmapBytes),
                (7, "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>", null)
            ]);

        var index = PdfObjectScanner.BuildPdfDocumentIndex(pdfBytes, "q_state.pdf").Value;
        var sceneRes = PdfContentStreamParser.ParseSinglePageScene(pdfBytes, index, 3, 1, "q_state.pdf");
        Assert.True(sceneRes.IsSuccess, sceneRes.Error?.Description);

        var spans = sceneRes.Value.TextSpans;
        Assert.Equal(3, spans.Count);

        var inner = spans[0];
        Assert.Equal("Inner", inner.Text);
        Assert.Equal(12.0, inner.FontSize, precision: 2); // 6pt * 2x CTM scale

        var inner2 = spans[1];
        Assert.Equal("Inner2", inner2.Text);
        // Inner2 moved by -8 TL inside 2x CTM -> +16pt down in top-left Y
        Assert.Equal(inner.Y + 16.0, inner2.Y, precision: 2);

        var restored = spans[2];
        // Restored /F1 CMap decoded <4142> -> "Fi"
        Assert.Equal("Fi", restored.Text);
        // Restored fontSize 12pt and unscaled CTM
        Assert.Equal(12.0, restored.FontSize, precision: 2);
        // Restored textLeading 18pt (after 8pt inner T*): baseline moved from y=200 to y=174 (+26pt top-left)
        Assert.Equal(26.0, restored.Y - (792.0 - 200.0 - 0.90 * 12.0), precision: 2);
        // Restored unscaled X = 100
        Assert.Equal(100.0, restored.X, precision: 2);
    }

    [Theory]
    [InlineData(90, 792.0, 612.0)]
    [InlineData(180, 612.0, 792.0)]
    [InlineData(270, 792.0, 612.0)]
    public void ParseSinglePageScene_AlignsTextAndShapesAcrossPageRotations(int rotate, double expectedW, double expectedH)
    {
        // Draw a rectangle at PDF (100, 520, 120, 80) and place a caption just below it at PDF (100, 500)
        byte[] content = Encoding.Latin1.GetBytes(
            "100 520 120 80 re S\n" +
            "BT /F1 12 Tf 100 500 Td (Fig. 1.1) Tj ET\n");

        byte[] pdfBytes = BuildMinimalPdf(
            catalogBody: "<< /Type /Catalog /Pages 2 0 R >>",
            pagesBody: "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>",
            extraObjects:
            [
                (3, $"<< /Type /Page /Parent 2 0 R /Rotate {rotate} /Contents 4 0 R >>", null),
                (4, $"<< /Length {content.Length} >>", content)
            ]);

        var index = PdfObjectScanner.BuildPdfDocumentIndex(pdfBytes, $"rot_{rotate}.pdf").Value;
        var sceneRes = PdfContentStreamParser.ParseSinglePageScene(pdfBytes, index, 3, 1, $"rot_{rotate}.pdf");
        Assert.True(sceneRes.IsSuccess, sceneRes.Error?.Description);

        var scene = sceneRes.Value;
        Assert.Equal(expectedW, scene.PageInfo.WidthPts);
        Assert.Equal(expectedH, scene.PageInfo.HeightPts);

        var shape = Assert.Single(scene.VectorShapes);
        var span = Assert.Single(scene.TextSpans);
        Assert.Equal("Fig. 1.1", span.Text);
        Assert.Equal(12.0, span.FontSize, precision: 2);

        if (rotate == 90)
        {
            // Under /Rotate 90, PDF +Y maps to TopLeft +X and PDF +X maps to TopLeft +Y:
            // Rect PDF y=[520..600] -> TopLeft X=[520..600], caption PDF y=500 -> TopLeft X < 520, overlapping Y range
            Assert.True(span.Right <= shape.Bounds.X + 1.0);
            Assert.True(span.Bottom > shape.Bounds.Y && span.Y < shape.Bounds.Bottom);
        }
        else if (rotate == 180)
        {
            // Under /Rotate 180, PDF +Y maps to TopLeft +Y (upside-down):
            // Rect PDF y=[520..600] -> TopLeft Y=[520..600], caption PDF y=500 -> TopLeft Y < 520, overlapping X range
            Assert.True(span.Bottom <= shape.Bounds.Y + 1.0);
            Assert.True(span.Right > shape.Bounds.X && span.X < shape.Bounds.Right);
        }
        else if (rotate == 270)
        {
            // Under /Rotate 270, PDF +Y maps to TopLeft -X:
            // Rect PDF y=[520..600] -> TopLeft X=[192..272], caption PDF y=500 -> TopLeft X >= 272, overlapping Y range
            Assert.True(span.X >= shape.Bounds.Right - 1.0);
            Assert.True(span.Bottom > shape.Bounds.Y && span.Y < shape.Bounds.Bottom);
        }
    }

    [Fact]
    public void ParsePageContentStream_HandlesRotatedTextMatrixAndAdvancesAlongBaseline()
    {
        // 90-degree CCW rotated Tm = [0, 1, -1, 0, 80, 200]: baseline runs upward along +Y in PDF space (upward along -Y in TopLeft)
        byte[] content = Encoding.Latin1.GetBytes(
            "BT\n" +
            "/F1 10 Tf\n" +
            "0 1 -1 0 80 200 Tm\n" +
            "(Fig. ) Tj\n" +
            "(2.1) Tj\n" +
            "ET\n");

        byte[] pdfBytes = BuildMinimalPdf(
            catalogBody: "<< /Type /Catalog /Pages 2 0 R >>",
            pagesBody: "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>",
            extraObjects:
            [
                (3, "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>", null),
                (4, $"<< /Length {content.Length} >>", content)
            ]);

        var index = PdfObjectScanner.BuildPdfDocumentIndex(pdfBytes, "rotated_tm.pdf").Value;
        var sceneRes = PdfContentStreamParser.ParseSinglePageScene(pdfBytes, index, 3, 1, "rotated_tm.pdf");
        Assert.True(sceneRes.IsSuccess, sceneRes.Error?.Description);

        var spans = sceneRes.Value.TextSpans;
        Assert.Equal(2, spans.Count);

        var first = spans[0];
        var second = spans[1];

        // Vertical text: height (along baseline) > width (across glyph ascent)
        Assert.True(first.EffectiveHeight > first.Width);
        Assert.Equal(10.0, first.FontSize, precision: 2);

        // Second Tj advances upward (smaller TopLeft Y) by adv = 5 chars * 10pt * 0.50 = 25pt, staying in the same X column
        Assert.Equal(first.X, second.X, precision: 2);
        Assert.Equal(first.Y - 15.0, second.Y, precision: 2);
        Assert.Equal(first.Y, second.Bottom, precision: 2);
    }

    private static byte[] BuildMinimalPdf(
        string catalogBody,
        string pagesBody,
        IReadOnlyList<(int Id, string Dict, byte[]? Stream)> extraObjects)
    {
        using var pdf = new MemoryStream();
        void W(string s)
        {
            var b = Encoding.Latin1.GetBytes(s);
            pdf.Write(b, 0, b.Length);
        }

        W("%PDF-1.4\n");
        var offsets = new SortedDictionary<int, long>();

        void WriteObj(int id, string dict, byte[]? stream)
        {
            offsets[id] = pdf.Position;
            W($"{id} 0 obj\n{dict}\n");
            if (stream is not null)
            {
                W("stream\n");
                pdf.Write(stream, 0, stream.Length);
                W("\nendstream\n");
            }
            W("endobj\n");
        }

        WriteObj(1, catalogBody, null);
        WriteObj(2, pagesBody, null);
        foreach (var (id, dict, stream) in extraObjects)
            WriteObj(id, dict, stream);

        int maxId = offsets.Keys.Max();
        long xref = pdf.Position;
        W($"xref\n0 {maxId + 1}\n0000000000 65535 f \n");
        for (int id = 1; id <= maxId; id++)
        {
            if (offsets.TryGetValue(id, out long off))
                W($"{off:D10} 00000 n \n");
            else
                W("0000000000 65535 f \n");
        }
        W($"trailer\n<< /Size {maxId + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}
