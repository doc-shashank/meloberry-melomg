using Melomg.Application.Addressing;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Models;
using Melomg.Infrastructure;
using Melomg.Infrastructure.Onnx;
using Melomg.Infrastructure.Persistence;
using Xunit;

namespace Melomg.UnitTests;

public sealed class FigureQueryParserAndDedupTests
{
    private static PdfDocument CreateSampleDoc()
    {
        var pages = new[]
        {
            PdfPageInfo.Create(1, 612, 792).Value,
            PdfPageInfo.Create(2, 612, 792).Value
        };

        var doc = PdfDocument.Create(
            "Doc_20261129_100000_001",
            "Natural Query Paper",
            "C:\\docs\\paper.pdf",
            "C:\\docs\\paper.pdf",
            "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
            "C:\\work\\Doc_20261129_100000_001",
            OnnxModelProfile.BuiltInModelName,
            0.35,
            DateTimeOffset.UtcNow,
            pages).Value;

        var box = BoundingBox.Create(40, 40, 200, 140).Value;
        Assert.True(doc.AddFigure("Fig_1", 1, FigureCategory.Figure, box, 0.92, "Figure 2.1: Architecture", "Fig. 2.1", DetectionSource.Hybrid, vocabPrefix: "Figure", figureNumber: "2.1").IsSuccess);
        Assert.True(doc.AddFigure("Fig_2", 1, FigureCategory.Diagram, box, 0.89, "Diagram 2.2: Flow", "Diagram 2.2", DetectionSource.Hybrid, vocabPrefix: "Diagram", figureNumber: "2.2").IsSuccess);
        Assert.True(doc.AddFigure("Fig_3", 2, FigureCategory.Chart, box, 0.88, "Chart 3.1: Benchmarks", "Chart 3.1", DetectionSource.Hybrid, vocabPrefix: "Chart", figureNumber: "3.1").IsSuccess);
        Assert.True(doc.AddFigure("Fig_4", 2, FigureCategory.Figure, box, 0.86, "Plate 4: Microscopy", "Plate 4", DetectionSource.Hybrid, vocabPrefix: "Plate", figureNumber: "4").IsSuccess);
        return doc;
    }

    [Theory]
    [InlineData("Figure 2.1", "2.1")]
    [InlineData("Fig. 2.1", "2.1")]
    [InlineData("Fig 2.1", "2.1")]
    [InlineData("Diagram 2.2", "2.2")]
    [InlineData("Chart 3.1", "3.1")]
    [InlineData("Plate 4", "4")]
    [InlineData("Image 2.1", "2.1")]
    [InlineData("#2.1", "2.1")]
    [InlineData("#Fig. 2.1", "2.1")]
    [InlineData("Figure #2.1", "2.1")]
    [InlineData("all", "all")]
    [InlineData("f2", "f2")]
    [InlineData("p1", "p1")]
    [InlineData("n:2.1", "n:2.1")]
    public void StripNaturalPrefix_StripsVisualPrefixesWhilePreservingReservedSelectors(string input, string expected)
    {
        Assert.Equal(expected, FigureQueryParser.StripNaturalPrefix(input));
    }

    [Fact]
    public void ParseSelector_PreservesReservedSelectors_AndStripsNaturalPrefixes()
    {
        var all = FigureQueryParser.ParseSelector("all");
        Assert.True(all.IsSuccess);
        Assert.Equal(FigureSelectorKind.All, all.Value.Kind);

        var idx = FigureQueryParser.ParseSelector("f2");
        Assert.True(idx.IsSuccess);
        Assert.Equal(FigureSelectorKind.FigureIndex, idx.Value.Kind);
        Assert.Equal(2, idx.Value.IndexOrPage);

        var page = FigureQueryParser.ParseSelector("p2");
        Assert.True(page.IsSuccess);
        Assert.Equal(FigureSelectorKind.Page, page.Value.Kind);
        Assert.Equal(2, page.Value.IndexOrPage);

        var lit = FigureQueryParser.ParseSelector("n:p2");
        Assert.True(lit.IsSuccess);
        Assert.Equal(FigureSelectorKind.LiteralNumber, lit.Value.Kind);
        Assert.Equal("p2", lit.Value.Value);

        var nat = FigureQueryParser.ParseSelector("Diagram #2.2");
        Assert.True(nat.IsSuccess);
        Assert.Equal(FigureSelectorKind.Number, nat.Value.Kind);
        Assert.Equal("2.2", nat.Value.Value);
    }

    [Fact]
    public void ResolveSelectors_CoalescesSplitNaturalPrefixTokens_AndResolvesAllModes()
    {
        var doc = CreateSampleDoc();

        // Split tokens as passed unquoted on CLI: ["Fig.", "2.1", "Diagram", "2.2", "Chart", "#3.1", "Plate", "4"]
        var multiRes = AddressResolver.ResolveSelectors(doc, ["Fig.", "2.1", "Diagram", "2.2", "Chart", "#3.1", "Plate", "4"]);
        Assert.True(multiRes.IsSuccess, multiRes.Error?.Description);
        Assert.Equal(["Fig_1", "Fig_2", "Fig_3", "Fig_4"], multiRes.Value.Select(f => f.Id).ToArray());

        // Quoted/natural forms + leading '#' + reserved selectors (fN, pN, n:..., all)
        var imageRes = AddressResolver.ResolveSelectors(doc, ["Image 2.1", "#2.2"]);
        Assert.True(imageRes.IsSuccess);
        Assert.Equal(["Fig_1", "Fig_2"], imageRes.Value.Select(f => f.Id).ToArray());

        var reservedRes = AddressResolver.ResolveSelectors(doc, ["f1", "p2", "n:2.2"]);
        Assert.True(reservedRes.IsSuccess);
        Assert.Equal(["Fig_1", "Fig_3", "Fig_4", "Fig_2"], reservedRes.Value.Select(f => f.Id).ToArray());

        var allRes = AddressResolver.ResolveSelectors(doc, ["all"]);
        Assert.True(allRes.IsSuccess);
        Assert.Equal(4, allRes.Value.Count);
    }

    [Fact]
    public void AddressResolver_Parse_AcceptsNaturalPrefixInHashFragment()
    {
        var parsed = AddressResolver.Parse("Doc_20261129_100000_001#Figure 2.1");
        Assert.True(parsed.IsSuccess);
        Assert.Equal(AddressKind.FigureNumber, parsed.Value.Kind);
        Assert.Equal("2.1", parsed.Value.RawNumber);
        Assert.False(parsed.Value.IsLiteralNumber);
    }

    [Fact]
    public void LiteralSelector_BypassesVisualPrefixStripping()
    {
        var doc = CreateSampleDoc();

        // Natural query strips "Fig." and matches "2.1"
        var natRes = AddressResolver.ResolveSelectors(doc, ["Fig. 2.1"]);
        Assert.True(natRes.IsSuccess);
        Assert.Equal(["Fig_1"], natRes.Value.Select(f => f.Id).ToArray());

        // Literal "n:Fig. 2.1" does NOT strip "Fig." and therefore must not match figure "2.1"
        var litPrefixedRes = AddressResolver.ResolveSelectors(doc, ["n:Fig. 2.1"]);
        Assert.False(litPrefixedRes.IsSuccess);

        // Literal "n:2.1" still matches exact number "2.1"
        var litExactRes = AddressResolver.ResolveSelectors(doc, ["n:2.1"]);
        Assert.True(litExactRes.IsSuccess);
        Assert.Equal(["Fig_1"], litExactRes.Value.Select(f => f.Id).ToArray());

        var parsedLit = AddressResolver.Parse("Doc_20261129_100000_001#n:Fig. 2.1");
        Assert.True(parsedLit.IsSuccess);
        Assert.Equal(AddressKind.FigureNumber, parsedLit.Value.Kind);
        Assert.Equal("Fig. 2.1", parsedLit.Value.RawNumber);
        Assert.True(parsedLit.Value.IsLiteralNumber);
    }

    [Fact]
    public async Task FindDocumentBySourcePdfAsync_DoesNotReuseStaleStore_WhenSameSizeAndMtimeButDifferentSha256()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "melomg_dedup_sha_" + Guid.NewGuid().ToString("N"));
        var appData = Path.Combine(tempRoot, "appdata");
        var workDir = Path.Combine(tempRoot, "work");
        var pdfPath = Path.Combine(tempRoot, "chapter.pdf");
        Directory.CreateDirectory(workDir);

        try
        {
            await File.WriteAllBytesAsync(pdfPath, "%PDF-1.4\n%%EOF\n"u8.ToArray());
            var fi = new FileInfo(pdfPath);
            var mtime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);

            var storageOpts = new MelomgStorageOptions { AppDataDirectory = appData };
            var workingDir = new WorkingDirectoryProvider();
            var settingsRepo = new SqliteModelSettingsRepository(storageOpts, new OnnxProtobufEngine(storageOpts));
            var wsRepo = new SqliteDocumentWorkspaceRepository(settingsRepo, workingDir);

            string originalSha = "1111111111111111111111111111111111111111111111111111111111111111";
            string modifiedSha = "2222222222222222222222222222222222222222222222222222222222222222";
            var doc = PdfDocument.Create(
                "Doc_20261129_100500_001",
                "Chapter",
                pdfPath,
                pdfPath,
                originalSha,
                Path.Combine(workDir, "Doc_20261129_100500_001"),
                OnnxModelProfile.BuiltInModelName,
                0.35,
                DateTimeOffset.UtcNow,
                [PdfPageInfo.Create(1, 612, 792).Value],
                WorkspaceMode.Standard,
                retainDatabase: true,
                sourceCanonicalPath: pdfPath,
                sourceSha256: originalSha,
                sourceFileSizeBytes: fi.Length,
                sourceLastWriteTimeUtc: mtime).Value;

            await wsRepo.CreateDocumentAsync(doc);

            // Matching SHA-256 reuses store
            var hit = await wsRepo.FindDocumentBySourcePdfAsync(pdfPath, originalSha, fi.Length, mtime);
            Assert.NotNull(hit);
            Assert.Equal(doc.Id, hit!.Document.Id);

            // Same canonical path, size, and mtime, but different SHA-256 -> must NOT reuse stale store
            var miss = await wsRepo.FindDocumentBySourcePdfAsync(pdfPath, modifiedSha, fi.Length, mtime);
            Assert.Null(miss);

            // When SHA-256 is omitted (null), canonical path + size + mtime fallback still matches
            var fallbackHit = await wsRepo.FindDocumentBySourcePdfAsync(pdfPath, null, fi.Length, mtime);
            Assert.NotNull(fallbackHit);
            Assert.Equal(doc.Id, fallbackHit!.Document.Id);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
