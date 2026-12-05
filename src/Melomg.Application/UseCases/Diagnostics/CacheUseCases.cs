using Melomg.Application.Abstractions;
using Melomg.Domain.Common;

namespace Melomg.Application.UseCases.Diagnostics;

public sealed record GetCacheStatusQuery();

public sealed class GetCacheStatusHandler(IDocumentCacheStore cacheStore)
{
    public async Task<Result<CacheStatusDto>> HandleAsync(GetCacheStatusQuery query, CancellationToken cancellationToken = default) =>
        Result<CacheStatusDto>.Success(await cacheStore.GetCacheStatusAsync(cancellationToken));
}

public sealed record ClearCacheCommand(bool IncludeProjects = false);

public sealed class ClearCacheHandler(IDocumentCacheStore cacheStore)
{
    public async Task<Result<CacheClearResultDto>> HandleAsync(ClearCacheCommand command, CancellationToken cancellationToken = default) =>
        Result<CacheClearResultDto>.Success(await cacheStore.ClearCacheAsync(command.IncludeProjects, cancellationToken));
}
