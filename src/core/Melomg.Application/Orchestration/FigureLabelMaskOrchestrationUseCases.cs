using Melomg.Application.Documents;
using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Orchestration;

internal static class FigureLabelDetectionHelpers
{
    public static async Task<(List<FigureMaskDto> SavedMasks, List<DetectedLabelDto> DetectedLabels)> LoadMasksAndDetectedLabelsAsync(
        FigureOwnerContext owner,
        IFigureLabelDetector labelDetector,
        IWorkingDirectoryProvider workingDirectoryProvider,
        CancellationToken cancellationToken)
    {
        var fig = owner.Figure;
        var savedDtos = fig.LabelMasks
            .Select(m => new FigureMaskDto(m.Index, m.BoundingBox, m.LabelText, FigureLabelMask.FormatStyle(m.Style), m.ColorHex, m.Polygon?.Points))
            .ToList();

        var detectedDtos = new List<DetectedLabelDto>();
        if (workingDirectoryProvider.FileExists(owner.Document.StoredPdfPath))
        {
            var labelsRes = await labelDetector.DetectLabelsInRegionAsync(
                owner.Document.StoredPdfPath, fig.PageNumber, fig.BoundingBox, cancellationToken);
            if (labelsRes.IsSuccess)
            {
                int idx = 1;
                foreach (var lbl in labelsRes.Value)
                    detectedDtos.Add(new DetectedLabelDto(idx++, lbl.Text, lbl.BoundingBox, Math.Round(lbl.FontSize, 2)));
            }
        }
        return (savedDtos, detectedDtos);
    }
}

public sealed record ListFigureMasksQuery(string Address);

public sealed record ListFigureMasksResponse(
    string FigureId, int PageNumber, IReadOnlyList<FigureMaskDto> SavedMasks, IReadOnlyList<DetectedLabelDto> DetectedLabels);

public sealed class ListFigureMasksHandler(
    AddressResolver resolver,
    IFigureLabelDetector labelDetector,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    public async Task<Result<ListFigureMasksResponse>> HandleAsync(ListFigureMasksQuery query, CancellationToken cancellationToken = default)
    {
        var ownerRes = await resolver.ResolveSingleFigureAsync(query.Address, cancellationToken);
        if (!ownerRes.IsSuccess) return ownerRes.Error!;

        var owner = ownerRes.Value;
        var (saved, detected) = await FigureLabelDetectionHelpers.LoadMasksAndDetectedLabelsAsync(
            owner, labelDetector, workingDirectoryProvider, cancellationToken);
        return new ListFigureMasksResponse(owner.Figure.Id, owner.Figure.PageNumber, saved, detected);
    }
}

public sealed record AutoMaskFigureLabelsCommand(string Address, string? MatchPatterns = null, string? Style = null, string? ColorHex = null);

public sealed record AutoMaskFigureLabelsResponse(string FigureId, int AddedCount, int TotalMasks, IReadOnlyList<FigureMaskDto> AddedMasks);

public sealed class AutoMaskFigureLabelsHandler(
    AddressResolver resolver,
    IDocumentWorkspaceRepository repository,
    IFigureLabelDetector labelDetector,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    public async Task<Result<AutoMaskFigureLabelsResponse>> HandleAsync(AutoMaskFigureLabelsCommand command, CancellationToken cancellationToken = default)
    {
        var ownerRes = await resolver.ResolveSingleFigureAsync(command.Address, cancellationToken);
        if (!ownerRes.IsSuccess) return ownerRes.Error!;

        var owner = ownerRes.Value;
        var (doc, fig) = (owner.Document, owner.Figure);
        var page = doc.GetPage(fig.PageNumber);
        if (page is null) return DocumentErrors.InvalidPageNumber(fig.PageNumber, doc.PageCount);

        var style = ObfuscationStyle.Solid;
        if (!string.IsNullOrWhiteSpace(command.Style) && !FigureLabelMask.TryParseStyle(command.Style, out style))
            return FigureErrors.InvalidObfuscationStyle(command.Style);

        string? normalizedColor = null;
        if (!string.IsNullOrWhiteSpace(command.ColorHex) && !FigureLabelMask.TryNormalizeColorHex(command.ColorHex, out normalizedColor))
            return FigureErrors.InvalidColorHex(command.ColorHex);

        if (!workingDirectoryProvider.FileExists(doc.StoredPdfPath)) return DocumentErrors.PdfFileNotFound(doc.StoredPdfPath);

        var labelsRes = await labelDetector.DetectLabelsInRegionAsync(doc.StoredPdfPath, fig.PageNumber, fig.BoundingBox, cancellationToken);
        if (!labelsRes.IsSuccess) return labelsRes.Error!;

        var patterns = ExtractionOptions.ParsePatterns(command.MatchPatterns);
        var addedDtos = new List<FigureMaskDto>();

        foreach (var label in labelsRes.Value)
        {
            if (patterns.Count > 0 && !ExtractionOptions.MatchesAnyPattern(label.Text, patterns))
                continue;
            if (fig.CaptionBoundingBox is { } capBox && label.BoundingBox.ComputeContainment(capBox) >= 0.50)
                continue;
            if (fig.LabelMasks.Any(existing => existing.BoundingBox.ComputeIoU(label.BoundingBox) >= 0.60))
                continue;

            Result<FigureLabelMask> addRes;
            if (label.Quad is { Count: >= 3 })
            {
                var clampedQuad = label.Quad.Select(p => new PdfPoint(
                    Math.Round(Math.Clamp(p.X, 0, page.WidthPts), 2),
                    Math.Round(Math.Clamp(p.Y, 0, page.HeightPts), 2))).ToList();
                var polyRes = PolygonRegion.Create(clampedQuad);
                addRes = polyRes.IsSuccess
                    ? fig.AddLabelMask(polyRes.Value, page, label.Text, style, normalizedColor)
                    : fig.AddLabelMask(label.BoundingBox.ClampToPage(page.WidthPts, page.HeightPts, 1, 1, 1, 1), page, label.Text, style, normalizedColor);
            }
            else
            {
                var safeBox = label.BoundingBox.ClampToPage(page.WidthPts, page.HeightPts, 1, 1, 1, 1);
                addRes = fig.AddLabelMask(safeBox, page, label.Text, style, normalizedColor);
            }
            if (!addRes.IsSuccess) return addRes.Error!;

            var m = addRes.Value;
            addedDtos.Add(new FigureMaskDto(m.Index, m.BoundingBox, m.LabelText, FigureLabelMask.FormatStyle(m.Style), m.ColorHex, m.Polygon?.Points));
        }

        if (addedDtos.Count > 0)
            await repository.SaveDocumentAsync(doc, cancellationToken);

        return new AutoMaskFigureLabelsResponse(fig.Id, addedDtos.Count, fig.LabelMasks.Count, addedDtos);
    }
}
