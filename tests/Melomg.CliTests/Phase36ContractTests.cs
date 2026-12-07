using System.Text.Json;
using Melomg.Cli.Abstractions;
using Melomg.Cli.Hosting;
using Xunit;
using static Melomg.CliTests.TestCliHarness;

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
            var version = data.GetProperty("version").GetString();
            Assert.Matches(@"^\d+\.\d+\.\d+", version ?? string.Empty);
            Assert.Equal(Melomg.Domain.Common.MelomgVersion.Current, version);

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

            string melomgRoot = Path.Combine(appData, "cache", "docs");
            Assert.Single(Directory.GetDirectories(melomgRoot, "Doc_*"));
            Assert.False(Directory.Exists(Path.Combine(root, ".meloberry")));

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

            // 4. melomg cache status & melomg cache clear --json
            var cacheStatusCon = new TestConsole();
            int csCode = await CliApplicationRunner.ExecuteAsync(["--json", "cache", "status"], cacheStatusCon, appData);
            Assert.Equal(ExitCodes.Success, csCode);
            using (var csDoc = JsonDocument.Parse(cacheStatusCon.StandardOutput.Trim()))
            {
                var data = csDoc.RootElement.GetProperty("data");
                Assert.True(data.GetProperty("cachedDocumentCount").GetInt32() >= 1);
                Assert.True(data.GetProperty("totalBytes").GetInt64() > 0);
            }

            var cacheClearCon = new TestConsole();
            int ccCode = await CliApplicationRunner.ExecuteAsync(["--json", "cache", "clear"], cacheClearCon, appData);
            Assert.Equal(ExitCodes.Success, ccCode);
            using (var ccDoc = JsonDocument.Parse(cacheClearCon.StandardOutput.Trim()))
            {
                var data = ccDoc.RootElement.GetProperty("data");
                Assert.True(data.GetProperty("removedDocuments").GetInt32() >= 1);
                Assert.True(data.GetProperty("freedBytes").GetInt64() > 0);
            }
            Assert.True(File.Exists(pdfPath1));
            Assert.False(Directory.Exists(melomgRoot) && Directory.GetDirectories(melomgRoot, "Doc_*").Length > 0);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            TryCleanup(root);
        }
    }
}
