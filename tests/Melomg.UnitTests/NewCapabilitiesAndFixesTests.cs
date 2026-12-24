using System.Text;
using Melomg.Application.Extraction;
using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Models;
using Melomg.Infrastructure.Configuration;
using Melomg.Infrastructure.Documents;
using Melomg.Infrastructure.Extraction;
using Melomg.Infrastructure.Kernel;
using Melomg.Infrastructure.Models;
using Melomg.Infrastructure.PdfAnalysis;
using Xunit;

namespace Melomg.UnitTests;

public sealed class NewCapabilitiesAndFixesTests
{
    [Fact]
    public void CaptionAnchorMatcher_MergeSameBaselineSpans_PreservesFontSizeAndMultiLineContinuation()
    {
        // Regression test: previously MergeSameBaselineSpans swapped FontSize and Height,
        // causing FontSize to inflate to EffectiveHeight and rejecting multi-line caption continuations.
        var spans = new List<ParsedTextSpan>
        {
            new(40, 500, 38, 10.0, "Fig. 2.1", Height: 12.5, IsBold: true),
            new(82, 500, 140, 10.0, "Structure of the nephron", Height: 12.5),
            new(40, 514, 180, 10.0, "showing glomerulus and tubules.", Height: 12.5)
        };

        var anchors = CaptionAnchorMatcher.ExtractPageCaptionAnchors(spans, 612, 792);
        var anchor = Assert.Single(anchors);
        Assert.Contains("Fig. 2.1", anchor.Text);
        Assert.Contains("Structure of the nephron", anchor.Text);
        Assert.Contains("showing glomerulus and tubules.", anchor.Text);
    }

    [Fact]
    public void PdfContentStreamParser_UsesFontWidthsAndTjKerning_AndCapturesRotatedQuad()
    {
        // Font /F1 with explicit /Widths: 'I' (73)=200, 'W' (87)=1000
        byte[] content = Encoding.Latin1.GetBytes(
            "BT\n" +
            "/F1 10 Tf\n" +
            "1 0 0 1 50 700 Tm (III) Tj\n" +
            "1 0 0 1 50 670 Tm (WWW) Tj\n" +
            "0.7071 0.7071 -0.7071 0.7071 200 500 Tm (Angled) Tj\n" +
            "ET\n");

        var pdfBytes = BuildSimplePdf(
            content,
            fontDict: "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /FirstChar 65 /LastChar 90 /Widths [600 600 600 600 600 600 600 600 200 600 600 600 800 600 600 600 600 600 600 600 600 600 1000 600 600 600] >>");

        var idx = PdfObjectScanner.BuildPdfDocumentIndex(pdfBytes, "widths.pdf").Value;
        var sceneRes = PdfContentStreamParser.ParseSinglePageScene(pdfBytes, idx, 3, 1, "widths.pdf");
        Assert.True(sceneRes.IsSuccess, sceneRes.Error?.Description);

        var spans = sceneRes.Value.TextSpans;
        Assert.Equal(3, spans.Count);

        var iii = spans[0];
        var www = spans[1];
        var angled = spans[2];

        // 3 * 200/1000 * 10 = 6pt vs 3 * 1000/1000 * 10 = 30pt
        Assert.InRange(iii.Width, 5.5, 6.5);
        Assert.InRange(www.Width, 29.5, 30.5);
        Assert.True(iii.IsBold);
        Assert.NotNull(angled.Quad);
        Assert.False(angled.Quad!.IsAxisAligned());
    }

    [Theory]
    [InlineData(ObfuscationStyle.Solid)]
    [InlineData(ObfuscationStyle.Whiteout)]
    [InlineData(ObfuscationStyle.Blur)]
    [InlineData(ObfuscationStyle.Pixelate)]
    public void ImageObfuscator_ApplyPolygonMask_ModifiesInteriorOnly_LeavingExteriorPixelsUntouched(ObfuscationStyle style)
    {
        const int w = 100, h = 100;
        var rgb = new byte[w * h * 3];
        // Checkerboard background + distinctive red marker inside triangle
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                rgb[i] = (byte)((x * 3 + y) % 200 + 20);
                rgb[i + 1] = (byte)((x + y * 5) % 200 + 20);
                rgb[i + 2] = 180;
            }
        }
        var original = (byte[])rgb.Clone();

        // Triangle with vertices (50, 15), (85, 85), (15, 85)
        var triangle = new List<(double X, double Y)> { (50, 15), (85, 85), (15, 85) };
        ImageObfuscator.ApplyPolygonMask(rgb, w, h, triangle, style, "#112233");

        // Corners (5,5), (95,5), (5,95), (95,95) are strictly outside the triangle and must be untouched
        foreach (var (px, py) in new[] { (5, 5), (95, 5), (20, 20), (80, 20) })
        {
            int idx = (py * w + px) * 3;
            Assert.Equal(original[idx], rgb[idx]);
            Assert.Equal(original[idx + 1], rgb[idx + 1]);
            Assert.Equal(original[idx + 2], rgb[idx + 2]);
        }

        // Centroid (50, 60) is strictly inside the triangle and must be modified
        int centerIdx = (60 * w + 50) * 3;
        bool changed = rgb[centerIdx] != original[centerIdx] ||
                       rgb[centerIdx + 1] != original[centerIdx + 1] ||
                       rgb[centerIdx + 2] != original[centerIdx + 2];
        Assert.True(changed, $"Interior pixel at (50,60) should be modified for style {style}.");
    }

    [Fact]
    public void PixelContourExtractor_TrimsLooseWhitespaceAndTracesOuterContourPolygon()
    {
        const int w = 120, h = 100;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)250); // near-white background

        // Draw a solid dark shape inside x=[30..89], y=[25..74] (60x50)
        for (int y = 25; y < 75; y++)
        {
            for (int x = 30; x < 90; x++)
            {
                int i = (y * w + x) * 3;
                rgb[i] = 20; rgb[i + 1] = 40; rgb[i + 2] = 120;
            }
        }

        var (tx, ty, tw, th) = PixelContourExtractor.ComputeTightPixelBounds(rgb, w, h);
        Assert.Equal(30, tx);
        Assert.Equal(25, ty);
        Assert.Equal(60, tw);
        Assert.Equal(50, th);

        var bg = PixelContourExtractor.EstimateBorderBackground(rgb, w, h);
        var mask = PixelContourExtractor.ExtractForegroundMask(rgb, w, h, bg);
        var contour = PixelContourExtractor.TraceOuterContour(mask, w, h);
        Assert.True(contour.Count >= 4, $"Expected contour polygon with >= 4 vertices, got {contour.Count}.");
        Assert.True(contour.Min(p => p.X) <= 31 && contour.Max(p => p.X) >= 88);
        Assert.True(contour.Min(p => p.Y) <= 26 && contour.Max(p => p.Y) >= 73);
    }

    [Fact]
    public void OnnxTextBoxDetector_ExtractBoxesFromProbabilityMap_FindsTextRegions()
    {
        const int mapW = 32, mapH = 32;
        var prob = new float[mapW * mapH];
        // Bright probability island at x=[8..15], y=[10..13]
        for (int y = 10; y <= 13; y++)
            for (int x = 8; x <= 15; x++)
                prob[y * mapW + x] = 0.85f;

        var cropPts = new BoundingBox(100, 200, 320, 320);
        var detected = OnnxTextBoxDetector.ExtractBoxesFromProbabilityMap(
            prob, mapW, mapH, threshold: 0.35f,
            inputW: 320, inputH: 320, scale: 1.0f, padX: 0f, padY: 0f,
            bmpW: 320, bmpH: 320, cropBoxPts: cropPts);

        var lbl = Assert.Single(detected);
        Assert.InRange(lbl.BoundingBox.X, 175, 185);
        Assert.InRange(lbl.BoundingBox.Y, 295, 305);
        Assert.True(lbl.BoundingBox.Width >= 70);
    }

    [Fact]
    public async Task PdfTextStructureExtractor_ExtractsHeadingsParagraphsDeHyphenatesAndExcludesHeadersAndFigureLabels()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg-text-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            byte[] content = Encoding.Latin1.GetBytes(
                "BT\n" +
                "/F1 9 Tf 1 0 0 1 290 770 Tm (12) Tj\n" +                          // Bare page number header (Y=22) -> excluded
                "/F2 18 Tf 1 0 0 1 60 710 Tm (Chapter 1: Renal Physiology) Tj\n" +    // H1 heading
                "/F1 10 Tf 1 0 0 1 60 675 Tm (The glomerulus filters plas-) Tj\n" +  // Paragraph line 1 (hyphenated)
                "/F1 10 Tf 1 0 0 1 60 662 Tm (ma into Bowman\\047s capsule.) Tj\n" + // Paragraph line 2
                "/F1 10 Tf 1 0 0 1 150 400 Tm (Glomerulus) Tj\n" +                   // Inside figure box -> excluded
                "ET\n");

            var pdfPath = Path.Combine(tempRoot, "renal.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildSimplePdf(
                content,
                fontDict: "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                secondFontDict: "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"));

            var opts = new MelomgStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var onnx = new OnnxProtobufEngine();
            var renderer = new PdfiumPageRenderer();
            var engine = new HybridOnnxPdfIngestionEngine(onnx, renderer);
            var extractor = new PdfTextStructureExtractor(engine);

            var page = PdfPageInfo.Create(1, 612, 792).Value;
            var fig = DocumentFigure.Create("Fig_1", "Doc_1", 1, FigureCategory.Diagram, new BoundingBox(100, 350, 200, 120), page, 0.9, null, "Fig. 1", DetectionSource.Manual).Value;

            var textOpts = DocumentTextExtractionOptions.Create(format: "markdown", includeCaptions: false, excludeHeadersFooters: true, deHyphenate: true).Value;
            var res = await extractor.ExtractTextAsync(pdfPath, "Doc_1", [fig], textOpts);
            Assert.True(res.IsSuccess, res.Error?.Description);

            var doc = res.Value;
            Assert.Contains(doc.Blocks, b => b.Kind == TextBlockKind.Heading && b.Text.Contains("Renal Physiology"));
            Assert.Contains(doc.Blocks, b => b.Kind == TextBlockKind.Paragraph && b.Text.Contains("filters plasma into"));
            Assert.DoesNotContain(doc.Blocks, b => b.Text.Trim() == "12");
            Assert.DoesNotContain(doc.Blocks, b => b.Text.Trim() == "Glomerulus");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SqliteModelSettingsRepository_PersistsDefaultsAndModelSlots()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var opts = new MelomgStorageOptions { AppDataDirectory = tempRoot };
            var settingsDb = new SqliteSettingsDatabase(opts);
            var onnx = new OnnxProtobufEngine();
            var defaultsRepo = new SqliteDefaultsRepository(settingsDb);
            var repo = new SqliteModelSettingsRepository(settingsDb, onnx);

            var def = await defaultsRepo.GetDefaultsAsync();
            Assert.Equal("png", def.Format);
            Assert.Equal(150, def.Dpi);

            var patchRes = def.ApplyPatch(format: "jpg", dpi: 240, tightBounds: true, extractContour: true, maskMode: "metadata-only");
            Assert.True(patchRes.IsSuccess);
            await defaultsRepo.SaveDefaultsAsync(def);

            var reloaded = await defaultsRepo.GetDefaultsAsync();
            Assert.Equal("jpg", reloaded.Format);
            Assert.Equal(240, reloaded.Dpi);
            Assert.True(reloaded.TightBounds);
            Assert.True(reloaded.ExtractContour);
            Assert.Equal(Melomg.Domain.Extraction.MaskOutputMode.MetadataOnly, reloaded.MaskMode);

            var slot = new ModelSlotProfile(ModelRole.TextDetection, "pp-ocrv5.onnx", @"C:\models\pp-ocrv5.onnx", true, 0.30, 0.45, 640, 640);
            await repo.SaveModelSlotAsync(slot);
            var loadedSlot = await repo.GetModelSlotAsync(ModelRole.TextDetection);
            Assert.NotNull(loadedSlot);
            Assert.Equal("pp-ocrv5.onnx", loadedSlot!.ModelName);

            await repo.DeleteModelSlotAsync(ModelRole.TextDetection);
            Assert.Null(await repo.GetModelSlotAsync(ModelRole.TextDetection));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] BuildSimplePdf(byte[] content, string fontDict, string? secondFontDict = null)
    {
        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }

        string fontRes = secondFontDict is null ? "/Font << /F1 5 0 R >>" : "/Font << /F1 5 0 R /F2 6 0 R >>";
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W($"<< /Type /Page /Parent 2 0 R /Resources << {fontRes} >> /Contents 4 0 R >>\nendobj\n");
        Obj(4); W($"<< /Length {content.Length} >>\nstream\n"); pdf.Write(content); W("\nendstream\nendobj\n");
        Obj(5); W($"{fontDict}\nendobj\n");
        if (secondFontDict is not null)
        {
            Obj(6); W($"{secondFontDict}\nendobj\n");
        }

        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}
