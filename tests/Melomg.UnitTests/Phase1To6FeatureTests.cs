using System.Text;
using Melomg.Domain.Documents;
using Melomg.Infrastructure.Documents;
using Melomg.Infrastructure.Extraction;
using Melomg.Infrastructure.Kernel;
using Melomg.Infrastructure.Models;
using Melomg.Infrastructure.PdfAnalysis;
using Xunit;

namespace Melomg.UnitTests;

public sealed class Phase1To6FeatureTests
{
    [Fact]
    public void CaptionAnchorMatcher_MergedSameBaselineSpans_PreservesFontSizeAndMultiLineContinuations()
    {
        // Regression for Phase 1 Bug #1: swapped FontSize and Height in MergeSameBaselineSpans
        var spans = new List<ParsedTextSpan>
        {
            new(60, 400, 44, 9.5, "Fig. 2.1:", 12.5, IsBold: true),
            new(108, 400, 180, 9.5, "Overview of the nephron filtration", 12.5),
            new(60, 415, 220, 9.5, "barrier across the glomerular capillaries.", 12.5)
        };

        var anchors = CaptionAnchorMatcher.ExtractPageCaptionAnchors(spans, 612, 792);
        var anchor = Assert.Single(anchors);
        Assert.Contains("Fig. 2.1:", anchor.Text);
        Assert.Contains("glomerular capillaries", anchor.Text);
    }

    [Fact]
    public void PolygonObfuscation_AllStyles_ModifyInteriorAndPreserveExteriorPixels()
    {
        int w = 100, h = 100;
        var triangle = new List<(double X, double Y)> { (50, 15), (85, 85), (15, 85) };

        foreach (var style in new[] { ObfuscationStyle.Solid, ObfuscationStyle.Whiteout, ObfuscationStyle.Blur, ObfuscationStyle.Pixelate })
        {
            var rgb = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 3;
                    // Distinct checkerboard pattern inside and outside so blur/pixelate/whiteout visibly change interior
                    bool dark = ((x / 3) + (y / 3)) % 2 == 0;
                    rgb[idx] = dark ? (byte)20 : (byte)230;
                    rgb[idx + 1] = dark ? (byte)40 : (byte)220;
                    rgb[idx + 2] = dark ? (byte)80 : (byte)240;
                }
            }
            var snapshot = (byte[])rgb.Clone();

            ImageObfuscator.ApplyPolygonMask(rgb, w, h, triangle, style, "#102030");

            // Corner (5,5) is far outside the triangle — must be 100% untouched
            int extIdx = (5 * w + 5) * 3;
            Assert.Equal(snapshot[extIdx], rgb[extIdx]);
            Assert.Equal(snapshot[extIdx + 1], rgb[extIdx + 1]);
            Assert.Equal(snapshot[extIdx + 2], rgb[extIdx + 2]);

            // Top-right corner (95,5) is outside — must be untouched
            int extIdx2 = (5 * w + 95) * 3;
            Assert.Equal(snapshot[extIdx2], rgb[extIdx2]);
            Assert.Equal(snapshot[extIdx2 + 1], rgb[extIdx2 + 1]);
            Assert.Equal(snapshot[extIdx2 + 2], rgb[extIdx2 + 2]);

            // Interior center (50, 60) must be modified
            int changedInterior = 0;
            for (int y = 45; y <= 75; y++)
            {
                for (int x = 40; x <= 60; x++)
                {
                    int idx = (y * w + x) * 3;
                    if (rgb[idx] != snapshot[idx] || rgb[idx + 1] != snapshot[idx + 1] || rgb[idx + 2] != snapshot[idx + 2])
                        changedInterior++;
                }
            }
            Assert.True(changedInterior > 200, $"Expected polygon interior pixels to change for style {style}, got {changedInterior}.");
        }
    }

    [Fact]
    public void PixelContourExtractor_TrimsWhitespaceToExactInkBounds_AndTracesCircleContour()
    {
        int w = 120, h = 120;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)252);

        // Draw filled circle centered at (60, 60) with radius 25 -> exact bounds [35..85]
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int dx = x - 60, dy = y - 60;
                if (dx * dx + dy * dy <= 25 * 25)
                {
                    int idx = (y * w + x) * 3;
                    rgb[idx] = 30;
                    rgb[idx + 1] = 90;
                    rgb[idx + 2] = 170;
                }
            }
        }

        var (bx, by, bw, bh) = PixelContourExtractor.ComputeTightPixelBounds(rgb, w, h);
        Assert.Equal(35, bx);
        Assert.Equal(35, by);
        Assert.Equal(51, bw);
        Assert.Equal(51, bh);

        var bg = PixelContourExtractor.EstimateBorderBackground(rgb, w, h);
        var fg = PixelContourExtractor.ExtractForegroundMask(rgb, w, h, bg);
        var contour = PixelContourExtractor.TraceOuterContour(fg, w, h, rdpEpsilon: 1.5);
        Assert.True(contour.Count >= 6, $"Expected simplified polygon contour with >=6 vertices, got {contour.Count}.");
        Assert.All(contour, pt =>
        {
            double dist = double.Hypot(pt.X - 60, pt.Y - 60);
            Assert.InRange(dist, 21.0, 29.0);
        });
    }

    [Fact]
    public void OnnxTextBoxDetector_ExtractsBoxesFromProbabilityMap()
    {
        int mapW = 64, mapH = 64;
        var prob = new float[mapW * mapH];
        for (int y = 20; y <= 26; y++)
            for (int x = 10; x <= 28; x++)
                prob[y * mapW + x] = 0.88f;

        var boxes = OnnxTextBoxDetector.ExtractBoxesFromProbabilityMap(
            prob, mapW, mapH, threshold: 0.35f,
            inputW: 640, inputH: 640, scale: 1.0f, padX: 0f, padY: 0f,
            bmpW: 640, bmpH: 640, cropBoxPts: new BoundingBox(100, 100, 320, 320));

        var detected = Assert.Single(boxes);
        Assert.InRange(detected.BoundingBox.X, 145, 155);
        Assert.InRange(detected.BoundingBox.Y, 195, 205);
        Assert.True(detected.BoundingBox.Width > 80);
    }

    [Fact]
    public async Task PdfTextStructureExtractor_ExtractsHeadingsParagraphsDeHyphenationLigatures_AndExcludesHeaders()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg-text-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string pdfPath = Path.Combine(tempRoot, "structured.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildTwoPageStructuredPdf());

            var opts = new MelomgStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var engine = new HybridOnnxPdfIngestionEngine(new OnnxProtobufEngine(), new PdfiumPageRenderer());
            var extractor = new PdfTextStructureExtractor(engine);

            var textOpts = DocumentTextExtractionOptions.Create(format: "markdown", includeCaptions: false, excludeHeadersFooters: true, deHyphenate: true, normalizeLigatures: true).Value;
            var res = await extractor.ExtractTextAsync(pdfPath, null, knownFigures: null, textOpts);
            Assert.True(res.IsSuccess, res.Error?.Description);

            var doc = res.Value;
            Assert.Equal(2, doc.PageCount);
            Assert.Contains(doc.Blocks, b => b.Kind == TextBlockKind.Heading && b.Text.Contains("Renal Physiology"));
            Assert.Contains(doc.Blocks, b => b.Kind == TextBlockKind.Paragraph && b.Text.Contains("filtration"));
            Assert.DoesNotContain(doc.Blocks, b => b.Text.Contains("Running Chapter Header"));

            string md = doc.ToMarkdown();
            Assert.Contains("# Renal Physiology", md);
            Assert.Contains("filtration", md);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] BuildTwoPageStructuredPdf()
    {
        byte[] p1 = Encoding.Latin1.GetBytes(
            "BT /F1 9 Tf 72 770 Td (Running Chapter Header 1) Tj ET\n" +
            "BT /F2 18 Tf 72 700 Td (Renal Physiology) Tj ET\n" +
            "BT /F1 10 Tf 72 670 Td (The nephron performs plasma filtra-) Tj 0 -13 Td (tion across the glomerular basement membrane.) Tj ET\n");

        byte[] p2 = Encoding.Latin1.GetBytes(
            "BT /F1 9 Tf 72 770 Td (Running Chapter Header 2) Tj ET\n" +
            "BT /F2 14 Tf 72 700 Td (Tubular Reabsorption) Tj ET\n" +
            "BT /F1 10 Tf 72 675 Td (Proximal convoluted tubules reabsorb glucose and amino acids.) Tj ET\n");

        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }

        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 7 0 R /F2 8 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        Obj(4); W("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 7 0 R /F2 8 0 R >> >> /Contents 6 0 R >>\nendobj\n");
        Obj(5); W($"<< /Length {p1.Length} >>\nstream\n"); pdf.Write(p1); W("\nendstream\nendobj\n");
        Obj(6); W($"<< /Length {p2.Length} >>\nstream\n"); pdf.Write(p2); W("\nendstream\nendobj\n");
        Obj(7); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        Obj(8); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>\nendobj\n");

        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}
