using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Melomg.Cli.Abstractions;
using Melomg.Cli.Hosting;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Melomg.CliTests;

public sealed class Phase36ContractTests
{
    [Fact]
    public async Task VersionJson_Returns230AndContractCapabilities()
    {
        var root = CreateTempRoot();
        var appData = Path.Combine(root, "appdata");
        try
        {
            var console = new TestConsole();
            int code = await CliApplicationRunner.ExecuteAsync(["version", "--json"], console, appData);
            Assert.Equal(ExitCodes.Success, code);

            using var doc = JsonDocument.Parse(console.StandardOutput.Trim());
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("2.3.0", data.GetProperty("version").GetString());

            var caps = data.GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Contains("extract.naturalQuery", caps);
            Assert.Contains("extract.dedupPdf", caps);
            Assert.Contains("prime.agentsMd", caps);
        }
        finally
        {
            TryCleanup(root);
        }
    }

    [Fact]
    public async Task PrimeAgentsMd_ReturnsCompactGuideAndTokenEstimate_WithCustomCliPrefix()
    {
        var root = CreateTempRoot();
        var appData = Path.Combine(root, "appdata");
        try
        {
            var defaultC = new TestConsole();
            int code1 = await CliApplicationRunner.ExecuteAsync(["prime", "--format", "agents-md", "--json"], defaultC, appData);
            Assert.Equal(ExitCodes.Success, code1);

            using (var doc = JsonDocument.Parse(defaultC.StandardOutput.Trim()))
            {
                Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
                var data = doc.RootElement.GetProperty("data");
                string guide = data.GetProperty("guide").GetString()!;
                int approxTokens = data.GetProperty("approximateTokens").GetInt32();

                Assert.StartsWith("## `melomg` PDF Extraction & Label Masking Reference\n", guide, StringComparison.Ordinal);
                Assert.InRange(approxTokens, 50, 250);
            }

            var customC = new TestConsole();
            int code2 = await CliApplicationRunner.ExecuteAsync(
                ["prime", "--format", "agents-md", "--cli-prefix", "mby-melomg", "--json"],
                customC,
                appData);
            Assert.Equal(ExitCodes.Success, code2);

            using (var doc2 = JsonDocument.Parse(customC.StandardOutput.Trim()))
            {
                string guide = doc2.RootElement.GetProperty("data").GetProperty("guide").GetString()!;
                Assert.StartsWith("## `mby-melomg` PDF Extraction & Label Masking Reference\n", guide, StringComparison.Ordinal);
                Assert.Contains("mby-melomg extract", guide, StringComparison.Ordinal);
                Assert.Contains("mby-melomg mask", guide, StringComparison.Ordinal);
            }

            // Invalid format fails with exit code 2
            var badFmtC = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError,
                await CliApplicationRunner.ExecuteAsync(["prime", "--format", "xml", "--json"], badFmtC, appData));
        }
        finally
        {
            TryCleanup(root);
        }
    }

    [Fact]
    public async Task ExtractNaturalQuery_And_DedupPdf_ReuseRetainedStoreBySha256AndCanonicalPath()
    {
        var root = CreateTempRoot();
        var appData = Path.Combine(root, "appdata");
        var out1 = Path.Combine(root, "out1");
        var out2 = Path.Combine(root, "out2");
        var out3 = Path.Combine(root, "out3");
        var originalCwd = Directory.GetCurrentDirectory();

        try
        {
            Directory.SetCurrentDirectory(root);
            var pdfBytes = BuildSamplePdfBytes();
            var pdfPath1 = Path.Combine(root, "textbook.pdf");
            var pdfPathCopy = Path.Combine(root, "textbook_duplicate.pdf");
            await File.WriteAllBytesAsync(pdfPath1, pdfBytes);
            await File.WriteAllBytesAsync(pdfPathCopy, pdfBytes);

            // 1. First extract with --retain-db using natural query ("Figure 2.1") creates a retained Doc_* store
            var c1 = new TestConsole();
            int code1 = await CliApplicationRunner.ExecuteAsync(
                ["--json", "extract", pdfPath1, "Figure 2.1", "-o", out1, "--retain-db", "--offline"],
                c1,
                appData);
            Assert.Equal(ExitCodes.Success, code1);

            string docId1;
            using (var d1 = JsonDocument.Parse(c1.StandardOutput.Trim()))
            {
                var data = d1.RootElement.GetProperty("data");
                docId1 = data.GetProperty("documentId").GetString()!;
                Assert.False(data.TryGetProperty("reusedExisting", out _));
                Assert.True(data.GetProperty("retainedDatabase").GetBoolean());
            }
            Assert.True(File.Exists(Path.Combine(out1, "fig_2.1.png")));

            string melomgRoot = Path.Combine(root, ".meloberry", "melomg");
            Assert.Single(Directory.GetDirectories(melomgRoot, "Doc_*"));

            // 2. Second extract on same PDF with unquoted split natural query ("Fig.", "2.2") + --retain-db reuses Doc_* automatically
            var c2 = new TestConsole();
            int code2 = await CliApplicationRunner.ExecuteAsync(
                ["--json", "extract", pdfPath1, "Fig.", "2.2", "-o", out2, "--retain-db", "--offline"],
                c2,
                appData);
            Assert.Equal(ExitCodes.Success, code2);

            using (var d2 = JsonDocument.Parse(c2.StandardOutput.Trim()))
            {
                var data = d2.RootElement.GetProperty("data");
                Assert.Equal(docId1, data.GetProperty("documentId").GetString());
                Assert.True(data.GetProperty("reusedExisting").GetBoolean());
            }
            Assert.True(File.Exists(Path.Combine(out2, "fig_2.2.png")));
            Assert.Single(Directory.GetDirectories(melomgRoot, "Doc_*"));

            // 3. Third extract on a byte-identical copy at a different path reuses the same Doc_* via SHA-256 match
            var c3 = new TestConsole();
            int code3 = await CliApplicationRunner.ExecuteAsync(
                ["--json", "extract", pdfPathCopy, "#2.1", "-o", out3, "--retain-db", "--offline"],
                c3,
                appData);
            Assert.Equal(ExitCodes.Success, code3);

            using (var d3 = JsonDocument.Parse(c3.StandardOutput.Trim()))
            {
                var data = d3.RootElement.GetProperty("data");
                Assert.Equal(docId1, data.GetProperty("documentId").GetString());
                Assert.True(data.GetProperty("reusedExisting").GetBoolean());
            }
            Assert.True(File.Exists(Path.Combine(out3, "fig_2.1.png")));
            Assert.Single(Directory.GetDirectories(melomgRoot, "Doc_*"));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            TryCleanup(root);
        }
    }

    private static byte[] BuildSamplePdfBytes()
    {
        var rgbPixels = new byte[16 * 16 * 3];
        for (int i = 0; i < rgbPixels.Length; i += 3) { rgbPixels[i] = 45; rgbPixels[i + 1] = 120; rgbPixels[i + 2] = 220; }
        byte[] compressedImg;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(rgbPixels, 0, rgbPixels.Length);
            compressedImg = ms.ToArray();
        }

        string p1Content =
            "q 220 0 0 160 80 500 cm /Im1 Do Q\n" +
            "BT /F1 11 Tf 82 478 Td (Fig. 2.1: Sample Architecture) Tj ET\n" +
            "1.5 w 0.1 0.2 0.3 RG 0.3 0.6 0.9 rg\n" +
            "90 160 50 90 re B 170 160 50 120 re B 80 160 m 260 160 l S\n" +
            "BT /F1 11 Tf 82 138 Td (Fig. 2.2: Throughput Chart) Tj ET\n";

        using var pdf = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); pdf.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new List<long>();
        void Obj(int id) { offs.Add(pdf.Position); W($"{id} 0 obj\n"); }
        Obj(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj(2); W("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        Obj(3); W("<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im1 4 0 R >> /Font << /F1 6 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        Obj(4); W($"<< /Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {compressedImg.Length} >>\nstream\n");
        pdf.Write(compressedImg, 0, compressedImg.Length);
        W("\nendstream\nendobj\n");
        byte[] p1Bytes = Encoding.Latin1.GetBytes(p1Content);
        Obj(5); W($"<< /Length {p1Bytes.Length} >>\nstream\n");
        pdf.Write(p1Bytes, 0, p1Bytes.Length);
        W("\nendstream\nendobj\n");
        Obj(6); W("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = pdf.Position;
        W($"xref\n0 {offs.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offs) W($"{off:D10} 00000 n \n");
        W($"trailer\n<< /Size {offs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static string CreateTempRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "melomg_p36_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryCleanup(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
