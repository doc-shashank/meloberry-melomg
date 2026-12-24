using System.Text;
using System.Text.Json;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Infrastructure.Documents;
using Melomg.Infrastructure.Extraction;
using Melomg.Infrastructure.Kernel;
using Melomg.Infrastructure.Models;
using Melomg.Infrastructure.PdfAnalysis;
using Xunit;

namespace Melomg.UnitTests;

public sealed class ExpandedCapabilitiesTests
{
    [Fact]
    public void DocumentSectionPartitioner_HigherLevelSingleFile_And_LowerLevelFlatFoldersWithParentBreadcrumbs()
    {
        var blocks = new List<DocumentTextBlock>
        {
            new(1, 1, TextBlockKind.Heading, 1, "Chapter 1: Cell Biology", new BoundingBox(60, 50, 300, 20), 18, true),
            new(2, 1, TextBlockKind.Heading, 2, "1.1 Membrane Structure", new BoundingBox(60, 90, 260, 16), 14, true),
            new(3, 1, TextBlockKind.Paragraph, null, "Phospholipids form a fluid bilayer.", new BoundingBox(60, 120, 420, 14), 10),
            new(4, 2, TextBlockKind.Heading, 2, "1.2 Organelles", new BoundingBox(60, 60, 220, 16), 14, true),
            new(5, 2, TextBlockKind.Paragraph, null, "Mitochondria generate ATP.", new BoundingBox(60, 90, 420, 14), 10)
        };

        // Higher-level split (splitLevel=1, folderThreshold=2) -> 1 singular file encompassing entire H1
        var h1Sections = DocumentSectionPartitioner.Partition(blocks, SectionSplitMode.Heading, splitLevel: 1, folderThreshold: 2);
        Assert.Single(h1Sections);
        Assert.False(h1Sections[0].IsFolder);
        Assert.Empty(h1Sections[0].ParentHeadings);
        Assert.Equal(5, h1Sections[0].Blocks.Count);

        // Lower-level split (splitLevel=2, folderThreshold=2) -> 2 flat folders, each carrying H1 parent breadcrumb
        var h2Sections = DocumentSectionPartitioner.Partition(blocks, SectionSplitMode.Heading, splitLevel: 2, folderThreshold: 2);
        Assert.Equal(2, h2Sections.Count);
        Assert.All(h2Sections, s => Assert.True(s.IsFolder));
        Assert.Equal(["# Chapter 1: Cell Biology"], h2Sections[0].ParentHeadings);
        Assert.Equal(["# Chapter 1: Cell Biology"], h2Sections[1].ParentHeadings);

        string md0 = h2Sections[0].RenderMarkdown();
        Assert.StartsWith("> **Part of:** # Chapter 1: Cell Biology", md0);
        Assert.Contains("## 1.1 Membrane Structure", md0);
        Assert.Contains("Phospholipids form a fluid bilayer.", md0);

        // Heading filter narrows to matching section only
        var filtered = DocumentSectionPartitioner.FilterByHeading(blocks, headingQuery: "Organelles", headingLevel: 2);
        Assert.Equal(2, filtered.Count);
        Assert.Contains(filtered, b => b.Text.Contains("Mitochondria"));
        Assert.DoesNotContain(filtered, b => b.Text.Contains("Phospholipids"));

        // Page-wise split produces per-page flat folders with active heading breadcrumb
        var pageSections = DocumentSectionPartitioner.Partition(blocks, SectionSplitMode.Page, totalPages: 2);
        Assert.Equal(2, pageSections.Count);
        Assert.Equal("page_001", pageSections[0].Slug);
        Assert.Equal("page_002", pageSections[1].Slug);
        Assert.All(pageSections, s => Assert.True(s.IsFolder));
        Assert.Contains("# Chapter 1: Cell Biology", pageSections[1].ParentHeadings);
    }

    [Fact]
    public void PdfTableStructureExtractor_ReconstructsRuledTableIntoMarkdown()
    {
        var page = new PdfPageInfo(1, 612, 792);
        var shapes = new List<ParsedVectorShape>
        {
            new(false, new BoundingBox(60, 100, 360, 1), 1, [new ParsedVectorSegment(60, 100, 420, 100)]),
            new(false, new BoundingBox(60, 125, 360, 1), 1, [new ParsedVectorSegment(60, 125, 420, 125)]),
            new(false, new BoundingBox(60, 150, 360, 1), 1, [new ParsedVectorSegment(60, 150, 420, 150)]),
            new(false, new BoundingBox(60, 100, 1, 50), 1, [new ParsedVectorSegment(60, 100, 60, 150)]),
            new(false, new BoundingBox(240, 100, 1, 50), 1, [new ParsedVectorSegment(240, 100, 240, 150)]),
            new(false, new BoundingBox(420, 100, 1, 50), 1, [new ParsedVectorSegment(420, 100, 420, 150)])
        };
        var spans = new List<ParsedTextSpan>
        {
            new(70, 108, 45, 10, "Metric", IsBold: true),
            new(250, 108, 40, 10, "Value", IsBold: true),
            new(70, 132, 30, 10, "ATP"),
            new(250, 132, 35, 10, "100%")
        };
        var scene = new ParsedPageScene(page, [], shapes, spans);
        var tbl = PdfTableStructureExtractor.ReconstructFromScene(
            scene, new BoundingBox(58, 98, 364, 54), "Fig_T1", "Table 1.1: Energy", "1.1");

        Assert.Equal(2, tbl.RowCount);
        Assert.Equal(2, tbl.ColumnCount);
        string md = tbl.ToMarkdown();
        Assert.Contains("| Metric | Value |", md);
        Assert.Contains("| --- | --- |", md);
        Assert.Contains("| ATP | 100% |", md);
    }

    [Fact]
    public void PixelContourExtractor_SnapMaskRectToInk_TightensOntoGlyphPixels_And_FitOrientedQuad()
    {
        int w = 60, h = 40;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)255); // white background

        // Paint dark glyph ink strictly inside x=[18..34], y=[14..22]
        for (int py = 14; py <= 22; py++)
            for (int px = 18; px <= 34; px++)
            {
                int idx = (py * w + px) * 3;
                rgb[idx] = 15; rgb[idx + 1] = 15; rgb[idx + 2] = 15;
            }

        var (sx, sy, sw, sh) = PixelContourExtractor.SnapMaskRectToInk(rgb, w, h, 10, 8, 36, 24, marginPx: 0);
        Assert.Equal(18, sx);
        Assert.Equal(14, sy);
        Assert.Equal(17, sw);
        Assert.Equal(9, sh);

        // Verify oriented quad fitting on a 45-degree diagonal cluster
        var diagPts = Enumerable.Range(0, 20).Select(i => ((double)i, (double)i)).ToList();
        var quad = PixelContourExtractor.FitOrientedQuad(diagPts);
        Assert.NotNull(quad);
        Assert.Equal(4, quad!.Count);
    }

    [Fact]
    public async Task PngJpegFigureExtractor_SupportsTableBoth_CoordsSidecar_SplitPanels_And_PreserveVectors()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "melomg_exp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string pdfPath = Path.Combine(tempRoot, "rich_content.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildRichTestPdfBytes());

            var opts = new MelomgStorageOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var onnx = new OnnxProtobufEngine();
            var renderer = new PdfiumPageRenderer();
            using var host = new NativeOnnxRuntimeSessionHost();
            var rt = new OnnxRuntimeManager(opts, onnx, host);
            var engine = new HybridOnnxPdfIngestionEngine(onnx, renderer, host, rt);
            var tableExt = new PdfTableStructureExtractor(engine);
            var vecExp = new PdfVectorSvgExporter(engine);
            var panelDet = new SubPanelDetector(engine);
            var extractor = new PngJpegFigureExtractor(renderer, engine, null, null, tableExt, vecExp, panelDet);

            var page = new PdfPageInfo(1, 612, 792);
            var doc = PdfDocument.Create("Doc_Exp", "Rich", pdfPath, pdfPath, "sha256", tempRoot, "builtin", 0.35, DateTimeOffset.UtcNow, [page]).Value;

            // 1. Table region (top of page: PDF y=610..730 => top-left y=62..182)
            Assert.True(doc.AddFigure("Fig_Tbl", 1, FigureCategory.Table, new BoundingBox(58, 60, 484, 124), 0.92, "Table 1.1: ATP", "Table 1.1", DetectionSource.Hybrid, vocabPrefix: "Table", figureNumber: "1.1").IsSuccess);
            // 2. Multi-panel vector diagram with (a)/(b) markers & labels (PDF y=200..400 => top-left y=392..592)
            Assert.True(doc.AddFigure("Fig_Multi", 1, FigureCategory.Diagram, new BoundingBox(58, 390, 484, 210), 0.94, "Fig. 2.1: Dual Panel", "Fig. 2.1", DetectionSource.Hybrid, vocabPrefix: "Fig.", figureNumber: "2.1").IsSuccess);

            string outDir = Path.Combine(tempRoot, "out");
            var extOpts = ExtractionOptions.Create(
                format: "png",
                dpi: 120,
                paddingPx: 4,
                tableFormat: "both",
                emitCoords: true,
                tightLabelMasks: false,
                splitPanels: true,
                preserveVectors: true).Value;

            Assert.False(extOpts.TightLabelMasks); // off by default
            var res = await extractor.ExtractFiguresAsync(doc, doc.Figures, extOpts, outDir);
            Assert.True(res.IsSuccess, res.Error?.Description);

            // Expect Table (image + .md + .coords.json + .svg), Parent Diagram (image + .coords.json + .svg), and 2 sub-panels (a & b)
            var tblArt = res.Value.First(a => a.FigureId == "Fig_Tbl");
            Assert.True(File.Exists(tblArt.OutputImagePath));
            Assert.NotNull(tblArt.OutputMarkdownPath);
            Assert.True(File.Exists(tblArt.OutputMarkdownPath));
            string tblMd = await File.ReadAllTextAsync(tblArt.OutputMarkdownPath!);
            Assert.Contains("| Metric |", tblMd);
            Assert.Contains("| ATP |", tblMd);

            var figArt = res.Value.First(a => a.FigureId == "Fig_Multi");
            Assert.NotNull(figArt.CoordsJsonPath);
            Assert.True(File.Exists(figArt.CoordsJsonPath));
            Assert.NotNull(figArt.VectorSvgPath);
            Assert.True(File.Exists(figArt.VectorSvgPath));
            Assert.Contains("<svg", await File.ReadAllTextAsync(figArt.VectorSvgPath!));

            // Coords file is standalone lightweight JSON array of elements
            using (var cj = JsonDocument.Parse(await File.ReadAllTextAsync(figArt.CoordsJsonPath!)))
            {
                Assert.Equal("1.0", cj.RootElement.GetProperty("schemaVersion").GetString());
                Assert.True(cj.RootElement.GetProperty("elements").GetArrayLength() >= 2);
                var el0 = cj.RootElement.GetProperty("elements")[0];
                Assert.Equal(4, el0.GetProperty("bboxPx").GetArrayLength());
                Assert.Equal(4, el0.GetProperty("bboxNorm").GetArrayLength());
            }

            // Sub-panels (a) and (b) were split out
            Assert.Contains(res.Value, a => a.ParentFigureId == "Fig_Multi" && a.PanelLabel == "a" && File.Exists(a.OutputImagePath));
            Assert.Contains(res.Value, a => a.ParentFigureId == "Fig_Multi" && a.PanelLabel == "b" && File.Exists(a.OutputImagePath));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static byte[] BuildRichTestPdfBytes()
    {
        var sb = new StringBuilder();
        // Table 1.1 (PDF y=610..730)
        sb.Append("0.1 0.1 0.1 RG 1 w\n");
        foreach (int y in new[] { 610, 650, 690, 730 })
            sb.Append($"60 {y} m 540 {y} l S\n");
        foreach (int x in new[] { 60, 260, 540 })
            sb.Append($"{x} 610 m {x} 730 l S\n");
        sb.Append("BT /F1 10 Tf 75 705 Td (Metric) Tj ET\n");
        sb.Append("BT /F1 10 Tf 275 705 Td (Value) Tj ET\n");
        sb.Append("BT /F1 10 Tf 75 665 Td (ATP) Tj ET\n");
        sb.Append("BT /F1 10 Tf 275 665 Td (100%) Tj ET\n");

        // Multi-panel diagram (PDF y=200..400 -> top-left y=392..592) with (a) and (b) markers
        sb.Append("0.2 0.4 0.8 RG 2 w 80 260 150 110 re S\n");
        sb.Append("0.8 0.3 0.2 RG 2 w 340 260 150 110 re S\n");
        sb.Append("0 0 0 rg\n");
        sb.Append("BT /F1 10 Tf 82 378 Td ((a)) Tj ET\n");
        sb.Append("BT /F1 10 Tf 342 378 Td ((b)) Tj ET\n");
        sb.Append("BT /F1 10 Tf 110 310 Td (LeftLabel) Tj ET\n");
        sb.Append("BT /F1 10 Tf 370 310 Td (RightLabel) Tj ET\n");

        byte[] pBytes = Encoding.Latin1.GetBytes(sb.ToString());
        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n");
        Obj(4); W($"<< /Length {pBytes.Length} >>\nstream\n"); pdf.Write(pBytes, 0, pBytes.Length); W("\nendstream\nendobj\n");
        Obj(5); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offs) W($"{off:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }
}
