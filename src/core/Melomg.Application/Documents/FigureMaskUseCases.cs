using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Documents;

internal static class FigureMutationHelpers
{
    public static async Task<Result<TResponse>> MutateFigureConditionalAsync<TResponse>(
        AddressResolver resolver, IDocumentWorkspaceRepository repository, string address,
        Func<FigureOwnerContext, Result<(TResponse Response, bool ShouldSave)>> mutate,
        CancellationToken cancellationToken)
    {
        var ownerRes = await resolver.ResolveSingleFigureAsync(address, cancellationToken);
        if (!ownerRes.IsSuccess) return ownerRes.Error!;

        var owner = ownerRes.Value;
        var res = mutate(owner);
        if (!res.IsSuccess) return res.Error!;

        if (res.Value.ShouldSave)
            await repository.SaveDocumentAsync(owner.Document, cancellationToken);

        return res.Value.Response;
    }

    public static Task<Result<TResponse>> MutateFigureAsync<TResponse>(
        AddressResolver resolver, IDocumentWorkspaceRepository repository, string address,
        Func<FigureOwnerContext, Result<TResponse>> mutate,
        CancellationToken cancellationToken) =>
        MutateFigureConditionalAsync<TResponse>(resolver, repository, address, owner =>
        {
            var res = mutate(owner);
            return res.IsSuccess ? (res.Value, true) : res.Error!;
        }, cancellationToken);
}

public sealed record FigureMaskDto(int Index, BoundingBox BoundingBoxPts, string? LabelText, string Style, string? ColorHex, IReadOnlyList<PdfPoint>? Polygon = null);

public sealed record DetectedLabelDto(int Index, string Text, BoundingBox BoundingBoxPts, double FontSize);

public sealed record AddFigureMaskCommand(
    string Address, double X, double Y, double Width, double Height,
    string? LabelText = null, string? Style = null, string? ColorHex = null,
    IReadOnlyList<PdfPoint>? Polygon = null);

public sealed record AddFigureMaskResponse(string FigureId, int PageNumber, FigureMaskDto AddedMask, int TotalMasks);

public sealed class AddFigureMaskHandler(AddressResolver resolver, IDocumentWorkspaceRepository repository)
{
    public Task<Result<AddFigureMaskResponse>> HandleAsync(AddFigureMaskCommand command, CancellationToken cancellationToken = default) =>
        FigureMutationHelpers.MutateFigureAsync<AddFigureMaskResponse>(resolver, repository, command.Address, owner =>
        {
            var page = owner.Document.GetPage(owner.Figure.PageNumber);
            if (page is null) return DocumentErrors.InvalidPageNumber(owner.Figure.PageNumber, owner.Document.PageCount);

            var style = ObfuscationStyle.Solid;
            if (!string.IsNullOrWhiteSpace(command.Style) && !FigureLabelMask.TryParseStyle(command.Style, out style))
                return FigureErrors.InvalidObfuscationStyle(command.Style);

            Result<FigureLabelMask> addRes;
            if (command.Polygon is { Count: >= 3 })
            {
                var polyRes = PolygonRegion.Create(command.Polygon);
                if (!polyRes.IsSuccess) return polyRes.Error!;
                addRes = owner.Figure.AddLabelMask(polyRes.Value, page, command.LabelText, style, command.ColorHex);
            }
            else
            {
                var boxRes = BoundingBox.Create(command.X, command.Y, command.Width, command.Height);
                if (!boxRes.IsSuccess) return boxRes.Error!;
                addRes = owner.Figure.AddLabelMask(boxRes.Value, page, command.LabelText, style, command.ColorHex);
            }
            if (!addRes.IsSuccess) return addRes.Error!;

            var added = addRes.Value;
            return new AddFigureMaskResponse(
                owner.Figure.Id, owner.Figure.PageNumber,
                new FigureMaskDto(added.Index, added.BoundingBox, added.LabelText, FigureLabelMask.FormatStyle(added.Style), added.ColorHex, added.Polygon?.Points),
                owner.Figure.LabelMasks.Count);
        }, cancellationToken);
}

public sealed record RemoveFigureMaskCommand(string Address, int MaskIndex);

public sealed record RemoveFigureMaskResponse(string FigureId, int RemovedMaskIndex, int RemainingMasks);

public sealed class RemoveFigureMaskHandler(AddressResolver resolver, IDocumentWorkspaceRepository repository)
{
    public Task<Result<RemoveFigureMaskResponse>> HandleAsync(RemoveFigureMaskCommand command, CancellationToken cancellationToken = default) =>
        FigureMutationHelpers.MutateFigureAsync<RemoveFigureMaskResponse>(resolver, repository, command.Address, owner =>
        {
            var res = owner.Figure.RemoveLabelMask(command.MaskIndex);
            return res.IsSuccess
                ? new RemoveFigureMaskResponse(owner.Figure.Id, command.MaskIndex, owner.Figure.LabelMasks.Count)
                : res.Error!;
        }, cancellationToken);
}

public sealed record ClearFigureMasksCommand(string Address);

public sealed record ClearFigureMasksResponse(string FigureId, int ClearedCount);

public sealed class ClearFigureMasksHandler(AddressResolver resolver, IDocumentWorkspaceRepository repository)
{
    public Task<Result<ClearFigureMasksResponse>> HandleAsync(ClearFigureMasksCommand command, CancellationToken cancellationToken = default) =>
        FigureMutationHelpers.MutateFigureConditionalAsync<ClearFigureMasksResponse>(resolver, repository, command.Address, owner =>
        {
            int cleared = owner.Figure.ClearLabelMasks();
            return (new ClearFigureMasksResponse(owner.Figure.Id, cleared), cleared > 0);
        }, cancellationToken);
}
