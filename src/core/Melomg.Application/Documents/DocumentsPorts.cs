using Melomg.Domain.Documents;

namespace Melomg.Application.Documents;

public sealed record DocumentLookupContext(PdfDocument Document, string StorageDirectory, string DatabasePath);

public sealed record FigureOwnerContext(PdfDocument Document, DocumentFigure Figure, string StorageDirectory, string DatabasePath);

public sealed record DocumentListItem(
    string DocumentId, string Title, int PageCount, int FigureCount, string ModelName,
    double ConfidenceThreshold, string StorageDirectory, DateTimeOffset IngestedAtUtc,
    string WorkspaceMode = "standard", string? VocabPrimaryPrefix = null);

public interface IDocumentWorkspaceRepository
{
    Task CreateDocumentAsync(PdfDocument document, CancellationToken cancellationToken = default);
    Task SaveDocumentAsync(PdfDocument document, CancellationToken cancellationToken = default);
    Task<DocumentLookupContext?> FindDocumentAsync(string documentId, CancellationToken cancellationToken = default);
    Task<DocumentLookupContext?> FindDocumentInDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);
    Task<DocumentLookupContext?> FindDocumentBySourcePdfAsync(
        string canonicalPath,
        string? sha256Hash,
        long? fileSizeBytes,
        DateTimeOffset? lastWriteTimeUtc,
        CancellationToken cancellationToken = default);
    Task<FigureOwnerContext?> FindFigureOwnerAsync(string figureId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentListItem>> ListDocumentsAsync(string? directoryFilter = null, CancellationToken cancellationToken = default);
    Task DeleteDocumentAsync(string documentId, CancellationToken cancellationToken = default);
    Task DiscardWorkspaceDatabaseAsync(string documentId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentTextBlock>?> LoadCachedTextBlocksAsync(string databasePath, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DocumentTextBlock>?>(null);
    Task SaveCachedTextBlocksAsync(string databasePath, IReadOnlyList<DocumentTextBlock> blocks, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

public interface IQaOverlayStore
{
    void Track(string workspaceStorageDir, IReadOnlyList<string> overlayImagePaths);
    int Cleanup(string workspaceStorageDir);
}

public sealed record CacheStatusDto(
    int CachedDocumentCount,
    int OrphanTempCount,
    int StaleRegistryCount,
    long TotalBytes,
    string CacheDirectory);

public sealed record CacheClearResultDto(
    int RemovedDocuments,
    int RemovedTempDirs,
    int PrunedRegistryEntries,
    long FreedBytes,
    string CacheDirectory);

public interface IDocumentCacheStore
{
    string GetDocumentCacheRootDirectory();
    Task<CacheStatusDto> GetCacheStatusAsync(CancellationToken cancellationToken = default);
    Task<CacheClearResultDto> ClearCacheAsync(bool includeProjects = false, CancellationToken cancellationToken = default);
}
