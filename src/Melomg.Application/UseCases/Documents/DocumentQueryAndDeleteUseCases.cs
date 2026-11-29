using Melomg.Application.Abstractions;
using Melomg.Application.Addressing;
using Melomg.Application.UseCases.Figures;
using Melomg.Domain.Common;
using Melomg.Domain.Documents;
using Melomg.Domain.Errors;
using Melomg.Domain.Extraction;

namespace Melomg.Application.UseCases.Documents;

public sealed record ListDocumentsQuery(string? Directory = null);

public sealed class ListDocumentsHandler(IDocumentWorkspaceRepository repository, IWorkingDirectoryProvider workingDirectoryProvider)
{
    public async Task<Result<IReadOnlyList<DocumentListItem>>> HandleAsync(ListDocumentsQuery query, CancellationToken cancellationToken = default)
    {
        string? normalized = string.IsNullOrWhiteSpace(query.Directory) ? null : workingDirectoryProvider.NormalizeDirectoryPath(query.Directory);
        var items = await repository.ListDocumentsAsync(normalized, cancellationToken);
        return Result<IReadOnlyList<DocumentListItem>>.Success(items);
    }
}

public sealed record GetTargetQuery(
    string Address,
    ViewMode View = ViewMode.Outline,
    int? PageNumber = null,
    string? Category = null,
    double? MinConfidence = null);

public sealed record GetTargetResponse(
    string Target,
    string View,
    string DocumentId,
    string? Title = null,
    int? PageCount = null,
    int? TotalFigures = null,
    DocumentVocabularyDto? Vocab = null,
    string? ModelName = null,
    double? ConfidenceThreshold = null,
    string? Sha256Hash = null,
    string? StorageDirectory = null,
    IReadOnlyList<PdfPageInfo>? Pages = null,
    IReadOnlyList<CategoryCountDto>? CategoryBreakdown = null,
    IReadOnlyList<FigureOutlineDto>? Figures = null,
    IReadOnlyList<FigureFullDto>? FullFigures = null,
    IReadOnlyList<FigureIdsDto>? Ids = null,
    FigureDetailResponse? Figure = null);

public sealed class GetTargetHandler(AddressResolver resolver, IFigureLabelDetector labelDetector)
{
    public async Task<Result<GetTargetResponse>> HandleAsync(GetTargetQuery query, CancellationToken cancellationToken = default)
    {
        var resolvedRes = await resolver.ResolveTargetAsync(query.Address, cancellationToken);
        if (!resolvedRes.IsSuccess) return resolvedRes.Error!;

        var resolved = resolvedRes.Value;
        var doc = resolved.DocumentContext.Document;
        string viewStr = query.View.ToString().ToLowerInvariant();

        if (resolved.Address.Kind is AddressKind.FigureId or AddressKind.FigureIndex or AddressKind.FigureNumber &&
            resolved.Figures.Count == 1 &&
            (query.PageNumber.HasValue || !string.IsNullOrWhiteSpace(query.Category) || query.MinConfidence.HasValue))
        {
            return new Error(
                "Cli.InvalidArgs",
                "List filters (--page, --category, --min-conf) cannot be used when targeting a single figure.",
                ErrorType.Validation);
        }

        // Single figure target (<figId> or <docId>#<num|fN>)
        if (resolved.Address.Kind is AddressKind.FigureId or AddressKind.FigureIndex or AddressKind.FigureNumber &&
            resolved.Figures.Count == 1)
        {
            var fig = resolved.Figures[0];
            if (query.View == ViewMode.Ids)
            {
                return new GetTargetResponse(
                    "figure", viewStr, doc.Id,
                    Ids: DocumentFigureMappingHelper.ToIds([fig]));
            }

            if (query.View == ViewMode.Outline)
            {
                return new GetTargetResponse(
                    "figure", viewStr, doc.Id,
                    Figures: DocumentFigureMappingHelper.ToOutlines([fig]));
            }

            var page = doc.GetPage(fig.PageNumber) ?? new PdfPageInfo(fig.PageNumber, 612, 792);
            var (savedMasks, detectedLabels) = await FigureUseCaseHelpers.LoadMasksAndDetectedLabelsAsync(
                new FigureOwnerContext(doc, fig, resolved.DocumentContext.StorageDirectory, resolved.DocumentContext.DatabasePath),
                labelDetector,
                cancellationToken);

            var detail = new FigureDetailResponse(
                fig.Id, doc.Id, fig.Index, fig.PageNumber, fig.PageFigureIndex,
                fig.Category.ToString().ToLowerInvariant(), fig.Confidence, DocumentFigure.FormatSourceTag(fig.Source),
                fig.Label, fig.VocabPrefix, fig.FigureNumber, fig.Caption, fig.BoundingBox, fig.CaptionBoundingBox,
                fig.BoundingBox.ToNormalized(page.WidthPts, page.HeightPts), page.WidthPts, page.HeightPts,
                fig.BoundingBox.ToPixelRect(ExtractionOptions.DefaultDpi, ExtractionOptions.DefaultPaddingPx, page.WidthPts, page.HeightPts),
                fig.LastExtractedPath, savedMasks, detectedLabels);

            return new GetTargetResponse("figure", viewStr, doc.Id, Figure: detail);
        }

        // Document / page / sub-panel list target
        FigureCategory? filterCategory = null;
        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            if (!DocumentFigure.TryParseCategory(query.Category, out var parsedCat))
                return FigureErrors.InvalidCategory(query.Category);
            filterCategory = parsedCat;
        }

        if (query.PageNumber.HasValue && doc.GetPage(query.PageNumber.Value) is null)
            return DocumentErrors.InvalidPageNumber(query.PageNumber.Value, doc.PageCount);

        if (query.MinConfidence.HasValue &&
            (!double.IsFinite(query.MinConfidence.Value) || query.MinConfidence.Value < 0 || query.MinConfidence.Value > 1))
            return FigureErrors.InvalidConfidence(query.MinConfidence.Value);

        var filtered = resolved.Figures
            .Where(f => (!query.PageNumber.HasValue || f.PageNumber == query.PageNumber.Value) &&
                        (!filterCategory.HasValue || f.Category == filterCategory.Value) &&
                        (!query.MinConfidence.HasValue || f.Confidence >= query.MinConfidence.Value))
            .ToList();

        if (query.View == ViewMode.Ids)
        {
            return new GetTargetResponse(
                "document", viewStr, doc.Id,
                Ids: DocumentFigureMappingHelper.ToIds(filtered));
        }

        var vocabDto = DocumentVocabularyDto.FromDomain(doc.Vocabulary);

        if (query.View == ViewMode.Outline)
        {
            return new GetTargetResponse(
                "document", viewStr, doc.Id,
                Title: doc.Title,
                PageCount: doc.PageCount,
                TotalFigures: doc.Figures.Count,
                Vocab: vocabDto,
                Figures: DocumentFigureMappingHelper.ToOutlines(filtered));
        }

        var breakdown = doc.Figures
            .GroupBy(f => f.Category)
            .OrderBy(g => g.Key.ToString(), StringComparer.Ordinal)
            .Select(g => new CategoryCountDto(g.Key.ToString().ToLowerInvariant(), g.Count()))
            .ToList();

        return new GetTargetResponse(
            "document", viewStr, doc.Id,
            Title: doc.Title,
            PageCount: doc.PageCount,
            TotalFigures: doc.Figures.Count,
            Vocab: vocabDto,
            ModelName: doc.ModelName,
            ConfidenceThreshold: doc.ConfidenceThreshold,
            Sha256Hash: doc.Sha256Hash,
            StorageDirectory: resolved.DocumentContext.StorageDirectory,
            Pages: doc.Pages,
            CategoryBreakdown: breakdown,
            FullFigures: DocumentFigureMappingHelper.ToFulls(filtered));
    }
}

public sealed record DeleteTargetCommand(string Address);

public sealed record DeleteTargetResponse(string DeletedId, string EntityKind, string? DocumentId = null, int? RemainingFigures = null);

public sealed class DeleteTargetHandler(AddressResolver resolver, IDocumentWorkspaceRepository repository)
{
    public async Task<Result<DeleteTargetResponse>> HandleAsync(DeleteTargetCommand command, CancellationToken cancellationToken = default)
    {
        var parsedRes = AddressResolver.Parse(command.Address);
        if (!parsedRes.IsSuccess) return parsedRes.Error!;

        if (parsedRes.Value.Kind == AddressKind.Document)
        {
            var lookup = await repository.FindDocumentAsync(parsedRes.Value.DocumentId!, cancellationToken);
            if (lookup is null) return DocumentErrors.NotFound(parsedRes.Value.DocumentId!);

            await repository.DeleteDocumentAsync(lookup.Document.Id, cancellationToken);
            return new DeleteTargetResponse(lookup.Document.Id, "document");
        }

        var ownerRes = await resolver.ResolveSingleFigureAsync(command.Address, cancellationToken);
        if (!ownerRes.IsSuccess) return ownerRes.Error!;

        var owner = ownerRes.Value;
        var delRes = owner.Document.DeleteFigure(owner.Figure.Id);
        if (!delRes.IsSuccess) return delRes.Error!;

        await repository.SaveDocumentAsync(owner.Document, cancellationToken);
        return new DeleteTargetResponse(owner.Figure.Id, "figure", owner.Document.Id, owner.Document.Figures.Count);
    }
}
