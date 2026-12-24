using Melomg.Application.Kernel;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Application.Documents;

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
