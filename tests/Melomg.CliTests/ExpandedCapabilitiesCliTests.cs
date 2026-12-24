using System.Text;
using System.Text.Json;
using Melomg.Cli.Abstractions;
using Melomg.Cli.Hosting;
using Xunit;

namespace Melomg.CliTests;

public sealed class ExpandedCapabilitiesCliTests
{
    [Fact]
    public async Task BundleAndTargetedText_HeadingSingleFile_LowerLevelFlatFolders_AssignedAndBulkLayouts_Work()
    {
        string root = TestCliHarness.CreateTempRoot("melomg_bundle_cli_");
        string appData = Path.Combine(root, "appdata");
        try
        {
            string pdfPath = Path.Combine(root, "chapter_study.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildStructuredChapterPdfBytes());

            // 1. Targeted heading text extraction (--heading + --level)
            var txtC = new TestConsole();
            int txtCode = await CliApplicationRunner.ExecuteAsync(
                ["text", pdfPath, "--heading", "Metabolism", "--level", "2", "--format", "markdown"],
                txtC,
                appData);
            Assert.Equal(ExitCodes.Success, txtCode);
            Assert.Contains("## Metabolism", txtC.StandardOutput);
            Assert.Contains("Glycolysis yields pyruvate.", txtC.StandardOutput);
            Assert.DoesNotContain("Membrane lipids are amphipathic.", txtC.StandardOutput);

            // 2. Higher-level bundle (split-level 1, folder-threshold 2) -> singular .md file
            string outH1 = Path.Combine(root, "bundle_h1");
            var b1C = new TestConsole();
            int b1Code = await CliApplicationRunner.ExecuteAsync(
                ["--json", "bundle", pdfPath, "-o", outH1, "--split", "heading", "--split-level", "1", "--folder-threshold", "2", "--asset-layout", "bulk", "--offline"],
                b1C,
                appData);
            Assert.Equal(ExitCodes.Success, b1Code);
            using (var doc = JsonDocument.Parse(b1C.StandardOutput))
            {
                var data = doc.RootElement.GetProperty("data");
                Assert.Equal("bulk", data.GetProperty("assetLayout").GetString());
                var secs = data.GetProperty("sections");
                Assert.Equal(1, secs.GetArrayLength());
                Assert.False(secs[0].GetProperty("isFolder").GetBoolean());
                string contentFile = Path.Combine(outH1, secs[0].GetProperty("contentPath").GetString()!);
                Assert.True(File.Exists(contentFile));
            }

            // 3. Lower-level bundle (split-level 2, folder-threshold 2, assigned layout) -> flat folders with parent breadcrumb
            string outH2 = Path.Combine(root, "bundle_h2");
            var b2C = new TestConsole();
            int b2Code = await CliApplicationRunner.ExecuteAsync(
                ["--json", "bundle", pdfPath, "-o", outH2, "--split", "heading", "--split-level", "2", "--folder-threshold", "2", "--asset-layout", "assigned", "--coords", "--table-format", "both", "--offline"],
                b2C,
                appData);
            Assert.Equal(ExitCodes.Success, b2Code);
            using (var doc = JsonDocument.Parse(b2C.StandardOutput))
            {
                var data = doc.RootElement.GetProperty("data");
                var secs = data.GetProperty("sections");
                Assert.True(secs.GetArrayLength() >= 2);
                foreach (var sec in secs.EnumerateArray())
                {
                    Assert.True(sec.GetProperty("isFolder").GetBoolean());
                    string relContent = sec.GetProperty("contentPath").GetString()!;
                    // Flat folder only: "<slug>/content.md" (no nested subdirectories)
                    Assert.Equal(2, relContent.Split('/').Length);
                    string fullContent = Path.Combine(outH2, relContent);
                    Assert.True(File.Exists(fullContent));
                    string md = await File.ReadAllTextAsync(fullContent);
                    Assert.StartsWith("> **Part of:** # Chapter 1: Biochemistry", md);
                }
                Assert.True(File.Exists(data.GetProperty("manifestPath").GetString()!));
            }
        }
        finally
        {
            TestCliHarness.TryCleanup(root);
        }
    }

    [Fact]
    public async Task Extract_SupportsTableFormatMarkdownAndBoth_Coords_And_ConfigDefaults()
    {
        string root = TestCliHarness.CreateTempRoot("melomg_tbl_cli_");
        string appData = Path.Combine(root, "appdata");
        try
        {
            string pdfPath = Path.Combine(root, "sample.pdf");
            await File.WriteAllBytesAsync(pdfPath, TestCliHarness.BuildSamplePdfBytes());

            // Verify config set/get round-trips new flags (tightLabelMasks defaults false)
            var getC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["--json", "config", "get"], getC, appData));
            using (var gd = JsonDocument.Parse(getC.StandardOutput))
            {
                Assert.False(gd.RootElement.GetProperty("data").GetProperty("tightLabelMasks").GetBoolean());
                Assert.Equal("image", gd.RootElement.GetProperty("data").GetProperty("tableFormat").GetString());
            }

            var setC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["--json", "config", "set", "tableFormat=both", "emitCoords=true", "splitPanels=true", "preserveVectors=true"],
                setC,
                appData));
            using (var sd = JsonDocument.Parse(setC.StandardOutput))
            {
                Assert.Equal("both", sd.RootElement.GetProperty("data").GetProperty("tableFormat").GetString());
                Assert.True(sd.RootElement.GetProperty("data").GetProperty("emitCoords").GetBoolean());
                Assert.True(sd.RootElement.GetProperty("data").GetProperty("splitPanels").GetBoolean());
                Assert.True(sd.RootElement.GetProperty("data").GetProperty("preserveVectors").GetBoolean());
            }

            // Extract with --coords and --preserve-vectors
            string outDir = Path.Combine(root, "out");
            var extC = new TestConsole();
            int extCode = await CliApplicationRunner.ExecuteAsync(
                ["--json", "extract", pdfPath, "all", "-o", outDir, "--coords", "--preserve-vectors", "--offline"],
                extC,
                appData);
            Assert.Equal(ExitCodes.Success, extCode);
            using (var ed = JsonDocument.Parse(extC.StandardOutput))
            {
                var arts = ed.RootElement.GetProperty("data").GetProperty("artifacts");
                Assert.True(arts.GetArrayLength() >= 1);
                string coordsPath = arts[0].GetProperty("coordsJsonPath").GetString()!;
                Assert.EndsWith(".coords.json", coordsPath);
                Assert.True(File.Exists(coordsPath));
            }
        }
        finally
        {
            TestCliHarness.TryCleanup(root);
        }
    }

    private static byte[] BuildStructuredChapterPdfBytes()
    {
        var sb = new StringBuilder();
        // H1 (font 20)
        sb.Append("BT /F1 20 Tf 60 730 Td (Chapter 1: Biochemistry) Tj ET\n");
        // H2 #1 (font 15)
        sb.Append("BT /F1 15 Tf 60 690 Td (Membranes) Tj ET\n");
        sb.Append("BT /F1 10 Tf 60 668 Td (Membrane lipids are amphipathic.) Tj ET\n");
        // Vector diagram under Membranes
        sb.Append("0.15 0.45 0.80 rg 70 540 160 90 re f 0.1 0.1 0.1 RG 1.5 w 70 540 160 90 re S\n");
        sb.Append("0 0 0 rg\n");
        sb.Append("BT /F1 10 Tf 100 585 Td (Bilayer) Tj ET\n");
        sb.Append("BT /F1 10 Tf 70 520 Td (Fig. 1.1: Lipid Bilayer) Tj ET\n");

        // H2 #2 (font 15)
        sb.Append("BT /F1 15 Tf 60 460 Td (Metabolism) Tj ET\n");
        sb.Append("BT /F1 10 Tf 60 438 Td (Glycolysis yields pyruvate.) Tj ET\n");

        // Gridded table under Metabolism
        sb.Append("BT /F1 10 Tf 60 410 Td (Table 1.1: Pathway Yields) Tj ET\n");
        sb.Append("0.1 0.1 0.1 RG 1 w\n");
        foreach (int y in new[] { 310, 350, 390 })
            sb.Append($"60 {y} m 460 {y} l S\n");
        foreach (int x in new[] { 60, 260, 460 })
            sb.Append($"{x} 310 m {x} 390 l S\n");
        sb.Append("BT /F1 10 Tf 75 365 Td (Pathway) Tj ET\n");
        sb.Append("BT /F1 10 Tf 275 365 Td (Net ATP) Tj ET\n");
        sb.Append("BT /F1 10 Tf 75 325 Td (Glycolysis) Tj ET\n");
        sb.Append("BT /F1 10 Tf 275 325 Td (2 ATP) Tj ET\n");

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
