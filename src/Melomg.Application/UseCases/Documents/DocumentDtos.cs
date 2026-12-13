using Melomg.Application.Abstractions;
using Melomg.Domain.Common;
using Melomg.Domain.Documents;

namespace Melomg.Application.UseCases.Documents;

public enum ViewMode { Outline, Full, Ids }

public sealed record DocumentVocabularyDto(
    string? Primary,
    IReadOnlyList<string> Prefixes,
    string Style,
    int Numbered,
    int Unnumbered)
{
    public static DocumentVocabularyDto FromDomain(DocumentVocabulary v) =>
        new(v.PrimaryPrefix, v.DetectedPrefixes, v.NumberingStyle, v.NumberedCount, v.UnnumberedCount);
}

public sealed record FigureOutlineDto(
    int I,
    string Id,
    string? Num,
    int Page,
    string Category,
    string Label,
    string? Caption);

public sealed record FigureIdsDto(
    int I,
    string Id,
    string? Num,
    int Page);

public sealed record FigureFullDto(
    int Index,
    string FigureId,
    int PageNumber,
    int PageFigureIndex,
    string Category,
    double Confidence,
    BoundingBox BoundingBoxPts,
    string Source,
    string Label,
    string? VocabPrefix,
    string? FigureNumber,
    string? Caption,
    BoundingBox? CaptionBoundingBoxPts,
    string? LastExtractedPath);

public sealed record FigureAnomalyDto(
    string Code,
    string Severity,
    string Message,
    string? ExpectedNumber = null,
    IReadOnlyList<int>? SuspectPages = null,
    IReadOnlyList<string>? FigureIds = null);

public sealed record CategoryCountDto(string Category, int Count);

internal static class DocumentFigureMappingHelper
{
    public static Result PopulateFigures(PdfDocument document, IReadOnlyList<DetectedFigureCandidate> candidates, IIdGenerator idGenerator)
    {
        foreach (var c in candidates)
        {
            var addResult = document.AddFigure(
                idGenerator.NewFigureId(), c.PageNumber, c.Category, c.BoundingBox, c.Confidence,
                c.Caption, c.Label, c.Source, targetIndex: null, captionBoundingBox: c.CaptionBoundingBox,
                vocabPrefix: c.VocabPrefix, figureNumber: c.FigureNumber);
            if (!addResult.IsSuccess) return addResult.Error!;
        }
        return Result.Success();
    }

    public static IReadOnlyList<FigureOutlineDto> ToOutlines(IEnumerable<DocumentFigure> figures) =>
        figures.Select(f => new FigureOutlineDto(
            f.Index, f.Id, f.FigureNumber, f.PageNumber,
            f.Category.ToString().ToLowerInvariant(), f.Label, f.Caption)).ToList();

    public static IReadOnlyList<FigureIdsDto> ToIds(IEnumerable<DocumentFigure> figures) =>
        figures.Select(f => new FigureIdsDto(f.Index, f.Id, f.FigureNumber, f.PageNumber)).ToList();

    public static IReadOnlyList<FigureFullDto> ToFulls(IEnumerable<DocumentFigure> figures) =>
        figures.Select(f => new FigureFullDto(
            f.Index, f.Id, f.PageNumber, f.PageFigureIndex,
            f.Category.ToString().ToLowerInvariant(), f.Confidence, f.BoundingBox,
            DocumentFigure.FormatSourceTag(f.Source), f.Label, f.VocabPrefix, f.FigureNumber,
            f.Caption, f.CaptionBoundingBox, f.LastExtractedPath)).ToList();
}
