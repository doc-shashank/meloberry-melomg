using System.Text.Json;
using Melomg.Application.Documents;
using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Orchestration;

public sealed record DocumentTextBlockDto(
    int Index,
    int PageNumber,
    string Kind,
    int? HeadingLevel,
    string Text,
    BoundingBox BoundingBoxPts,
    double FontSize,
    bool IsBold,
    bool IsItalic)
{
    public static DocumentTextBlockDto FromDomain(DocumentTextBlock b) => new(
        b.Index,
        b.PageNumber,
        b.Kind switch
        {
            TextBlockKind.Heading => "heading",
            TextBlockKind.ListItem => "listItem",
            TextBlockKind.Caption => "caption",
            TextBlockKind.HeaderFooter => "headerFooter",
            TextBlockKind.Table => "table",
            _ => "paragraph"
        },
        b.HeadingLevel,
        b.Text,
        b.BoundingBoxPts,
        b.FontSize,
        b.IsBold,
        b.IsItalic);
}

public sealed record ExtractTextCommand(
    string Target,
    string? Pages = null,
    string Format = "markdown",
    bool IncludeCaptions = false,
    bool ExcludeHeadersFooters = true,
    bool DeHyphenate = true,
    bool NormalizeLigatures = true,
    bool RefreshCache = false,
    string? OutputPath = null,
    string? HeadingQuery = null,
    int? HeadingLevel = null,
    bool IncludeTables = true);

public sealed record ExtractTextResponse(
    string? DocumentId,
    string SourcePdfPath,
    int PageCount,
    string Format,
    int BlockCount,
    int HeadingCount,
    int ParagraphCount,
    bool FromCache,
    string? OutputFilePath,
    string? Markdown,
    IReadOnlyList<DocumentTextBlockDto>? Blocks);

public sealed class ExtractTextHandler(
    AddressResolver resolver,
    IDocumentWorkspaceRepository repository,
    IPdfTextExtractor textExtractor,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceFileSystem workspaceFileSystem)
{
    public async Task<Result<ExtractTextResponse>> HandleAsync(
        ExtractTextCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
            return FigureErrors.InvalidAddress(string.Empty, "Target PDF path or Doc_<id> is required.");

        var optsRes = DocumentTextExtractionOptions.Create(
            command.Pages,
            command.Format,
            command.IncludeCaptions,
            command.ExcludeHeadersFooters,
            command.DeHyphenate,
            command.NormalizeLigatures,
            command.HeadingQuery,
            command.HeadingLevel,
            command.IncludeTables);
        if (!optsRes.IsSuccess) return optsRes.Error!;
        var options = optsRes.Value;

        string target = command.Target.Trim();
        string pdfPath;
        string? documentId = null;
        string? databasePath = null;
        int knownPageCount = 0;
        IReadOnlyList<DocumentFigure>? knownFigures = null;
        IReadOnlyList<int>? pageFilter = options.Pages;

        bool looksLikeId = !workingDirectoryProvider.FileExists(target) &&
                           !workingDirectoryProvider.DirectoryExists(target) &&
                           AddressResolver.LooksLikeEntityIdAddress(target);

        if (looksLikeId)
        {
            var parsedRes = AddressResolver.Parse(target);
            if (!parsedRes.IsSuccess) return parsedRes.Error!;
            var parsed = parsedRes.Value;
            if (parsed.Kind is not (AddressKind.Document or AddressKind.Page))
                return FigureErrors.InvalidAddress(target, "Text extraction expects a PDF path, Doc_<id>, or Doc_<id>#p<page>.");

            var docRes = await resolver.ResolveDocumentAsync(parsed.DocumentId!, cancellationToken);
            if (!docRes.IsSuccess) return docRes.Error!;

            var ctx = docRes.Value;
            pdfPath = ctx.Document.StoredPdfPath;
            documentId = ctx.Document.Id;
            databasePath = ctx.DatabasePath;
            knownPageCount = ctx.Document.PageCount;
            knownFigures = ctx.Document.Figures;
            if (parsed.Kind == AddressKind.Page && parsed.IndexOrPage.HasValue)
                pageFilter = [parsed.IndexOrPage.Value];
        }
        else
        {
            pdfPath = Path.GetFullPath(target);
            if (!workingDirectoryProvider.FileExists(pdfPath))
                return DocumentErrors.PdfFileNotFound(pdfPath);
        }

        IReadOnlyList<DocumentTextBlock>? allBlocks = null;
        int pageCount = knownPageCount;
        bool fromCache = false;

        bool canUseDefaultCache = !string.IsNullOrWhiteSpace(databasePath) &&
                                  !command.RefreshCache &&
                                  options.DeHyphenate &&
                                  options.NormalizeLigatures;

        if (canUseDefaultCache)
        {
            var cached = await repository.LoadCachedTextBlocksAsync(databasePath!, cancellationToken);
            if (cached is { Count: > 0 })
            {
                allBlocks = cached;
                fromCache = true;
            }
        }

        if (allBlocks is null)
        {
            // When caching into a Doc_*.db workspace, extract full document blocks so partial page queries don't poison the cache.
            var extractOpts = !string.IsNullOrWhiteSpace(databasePath)
                ? options with { Pages = null, IncludeCaptions = true, ExcludeHeadersFooters = false }
                : options with { Pages = pageFilter };

            var extractedRes = await textExtractor.ExtractTextAsync(pdfPath, documentId, knownFigures, extractOpts, cancellationToken);
            if (!extractedRes.IsSuccess) return extractedRes.Error!;

            allBlocks = extractedRes.Value.Blocks;
            pageCount = extractedRes.Value.PageCount;

            if (!string.IsNullOrWhiteSpace(databasePath) && options.DeHyphenate && options.NormalizeLigatures)
            {
                await repository.SaveCachedTextBlocksAsync(databasePath!, allBlocks, cancellationToken);
            }
        }

        var pageSet = pageFilter is { Count: > 0 } ? new HashSet<int>(pageFilter) : null;
        var filtered = new List<DocumentTextBlock>();
        int reindex = 1;
        foreach (var b in allBlocks)
        {
            if (pageSet is not null && !pageSet.Contains(b.PageNumber))
                continue;
            if (!options.IncludeCaptions && b.Kind == TextBlockKind.Caption)
                continue;
            if (options.ExcludeHeadersFooters && b.Kind == TextBlockKind.HeaderFooter)
                continue;
            if (!options.IncludeTables && b.Kind == TextBlockKind.Table)
                continue;
            filtered.Add(b with { Index = reindex++ });
        }

        if (!string.IsNullOrWhiteSpace(options.HeadingQuery) || options.HeadingLevel.HasValue)
        {
            var headingFiltered = DocumentSectionPartitioner.FilterByHeading(filtered, options.HeadingQuery, options.HeadingLevel);
            filtered = headingFiltered.Select((b, i) => b with { Index = i + 1 }).ToList();
        }

        var finalDoc = new ExtractedTextDocument(documentId, pdfPath, pageCount, filtered, fromCache);
        string markdown = finalDoc.ToMarkdown();
        var blockDtos = filtered.Select(DocumentTextBlockDto.FromDomain).ToList();

        string? outFilePath = null;
        if (!string.IsNullOrWhiteSpace(command.OutputPath))
        {
            outFilePath = Path.GetFullPath(command.OutputPath.Trim());
            string? parentDir = Path.GetDirectoryName(outFilePath);
            if (!string.IsNullOrWhiteSpace(parentDir))
                workspaceFileSystem.EnsureDirectoryExists(parentDir);

            if (options.Format == "markdown")
            {
                await workspaceFileSystem.WriteTextFileAsync(outFilePath, markdown, cancellationToken);
            }
            else if (options.Format == "json")
            {
                string jsonOut = JsonSerializer.Serialize<IReadOnlyList<DocumentTextBlockDto>>(blockDtos, OrchestrationJsonContext.Default.IReadOnlyListDocumentTextBlockDto);
                await workspaceFileSystem.WriteTextFileAsync(outFilePath, jsonOut, cancellationToken);
            }
        }

        int headingCount = filtered.Count(b => b.Kind == TextBlockKind.Heading);
        int paragraphCount = filtered.Count(b => b.Kind is TextBlockKind.Paragraph or TextBlockKind.ListItem);

        return new ExtractTextResponse(
            documentId,
            pdfPath,
            pageCount,
            options.Format,
            filtered.Count,
            headingCount,
            paragraphCount,
            fromCache,
            outFilePath,
            options.Format == "markdown" ? markdown : null,
            options.Format == "json" ? blockDtos : null);
    }
}
