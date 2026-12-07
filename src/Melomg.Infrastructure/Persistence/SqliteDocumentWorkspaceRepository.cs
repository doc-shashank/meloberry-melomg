using System.Globalization;
using Melomg.Application.Abstractions;
using Melomg.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace Melomg.Infrastructure.Persistence;

public sealed class SqliteDocumentWorkspaceRepository(
    SqliteModelSettingsRepository registry,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IQaOverlayStore? qaOverlayStore = null) : IDocumentWorkspaceRepository
{
    private readonly IQaOverlayStore _qaOverlayStore = qaOverlayStore ?? new FileSystemQaOverlayStore();

    public Task CreateDocumentAsync(PdfDocument document, CancellationToken cancellationToken = default) =>
        SaveDocumentAsync(document, cancellationToken);

    public async Task SaveDocumentAsync(PdfDocument document, CancellationToken cancellationToken = default)
    {
        var dbPath = Path.Combine(document.WorkingDirectory, $"{document.Id}.db");
        Directory.CreateDirectory(document.WorkingDirectory);
        Directory.CreateDirectory(Path.Combine(document.WorkingDirectory, "figures"));

        await using (var conn = SqliteWorkspaceMapper.OpenWorkspaceConnection(dbPath))
        {
            await conn.OpenAsync(cancellationToken);
            await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
            await SqliteWorkspaceMapper.EnsureWorkspaceSchemaAsync(conn, cancellationToken);

            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);
            await SqliteWorkspaceMapper.WriteDocumentAsync(conn, tx, document, cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        await RegisterDocumentAsync(document, dbPath, cancellationToken);
    }

    public async Task<DocumentLookupContext?> FindDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        var entry = await ResolveDocumentEntryAsync(documentId, cancellationToken);
        if (entry is null) return null;

        var doc = await SqliteWorkspaceMapper.LoadDocumentAsync(entry.DbPath, entry.StorageDirectory, cancellationToken);
        return doc is null ? null : new DocumentLookupContext(doc, entry.StorageDirectory, entry.DbPath);
    }

    public async Task<FigureOwnerContext?> FindFigureOwnerAsync(string figureId, CancellationToken cancellationToken = default)
    {
        await registry.EnsureInitializedAsync(cancellationToken);

        string? documentId = await QueryFigureDocumentIdAsync(figureId, cancellationToken);
        if (documentId is null)
        {
            await ScanDirectoryForDocumentsAsync(workingDirectoryProvider.GetCurrentDirectory(), cancellationToken);
            documentId = await QueryFigureDocumentIdAsync(figureId, cancellationToken);
        }

        if (documentId is null) return null;

        var docLookup = await FindDocumentAsync(documentId, cancellationToken);
        var figure = docLookup?.Document.FindFigure(figureId);
        return docLookup is null || figure is null
            ? null
            : new FigureOwnerContext(docLookup.Document, figure, docLookup.StorageDirectory, docLookup.DatabasePath);
    }

    public async Task<IReadOnlyList<DocumentListItem>> ListDocumentsAsync(string? directoryFilter = null, CancellationToken cancellationToken = default)
    {
        var scanDir = string.IsNullOrWhiteSpace(directoryFilter)
            ? workingDirectoryProvider.GetCurrentDirectory()
            : directoryFilter;

        await ScanDirectoryForDocumentsAsync(scanDir, cancellationToken);
        await registry.EnsureInitializedAsync(cancellationToken);

        var items = new List<DocumentListItem>();
        var staleDocIds = new List<string>();
        await using (var conn = registry.OpenSettingsConnection())
        {
            await conn.OpenAsync(cancellationToken);
            await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT DocumentId, Title, PageCount, FigureCount, ModelName, ConfidenceThreshold, DbPath, StorageDirectory, IngestedAtUtc, WorkspaceMode, VocabPrimaryPrefix
                FROM DocumentRegistry
                ORDER BY IngestedAtUtc DESC;
                """;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                string docId = reader.GetString(0);
                string dbPath = reader.GetString(6);
                string storageDir = reader.GetString(7);
                if (!File.Exists(dbPath))
                {
                    staleDocIds.Add(docId);
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(directoryFilter) && !IsInsideOrEqualDirectory(storageDir, directoryFilter))
                    continue;

                var ingestedAt = DateTimeOffset.TryParse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                    ? dt
                    : DateTimeOffset.MinValue;
                string modeStr = reader.IsDBNull(9) ? "standard" : reader.GetString(9);
                string? vocabPrimary = reader.IsDBNull(10) ? null : reader.GetString(10);

                items.Add(new DocumentListItem(
                    docId, reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3),
                    reader.GetString(4), reader.GetDouble(5), storageDir, ingestedAt, modeStr, vocabPrimary));
            }
        }

        foreach (var staleId in staleDocIds)
            await DeregisterDocumentAsync(staleId, cancellationToken);

        return items;
    }

    public async Task<DocumentLookupContext?> FindDocumentInDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath)) return null;

        var fullDir = Path.GetFullPath(directoryPath);
        foreach (var dbPath in Directory.EnumerateFiles(fullDir, "Doc_*.db").OrderByDescending(File.GetLastWriteTimeUtc))
        {
            var doc = await SqliteWorkspaceMapper.LoadDocumentAsync(dbPath, fullDir, cancellationToken);
            if (doc is not null)
            {
                await RegisterDocumentAsync(doc, dbPath, cancellationToken);
                return new DocumentLookupContext(doc, fullDir, dbPath);
            }
        }

        foreach (var subDir in Directory.EnumerateDirectories(fullDir, "Doc_*"))
        {
            var candidateDb = Path.Combine(subDir, $"{Path.GetFileName(subDir)}.db");
            if (!File.Exists(candidateDb)) continue;
            var doc = await SqliteWorkspaceMapper.LoadDocumentAsync(candidateDb, subDir, cancellationToken);
            if (doc is not null)
            {
                await RegisterDocumentAsync(doc, candidateDb, cancellationToken);
                return new DocumentLookupContext(doc, subDir, candidateDb);
            }
        }

        return null;
    }

    public async Task<DocumentLookupContext?> FindDocumentBySourcePdfAsync(
        string canonicalPath,
        string? sha256Hash,
        long? fileSizeBytes,
        DateTimeOffset? lastWriteTimeUtc,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(canonicalPath) && string.IsNullOrWhiteSpace(sha256Hash))
            return null;

        await ScanDirectoryForDocumentsAsync(workingDirectoryProvider.GetCurrentDirectory(), cancellationToken);
        await registry.EnsureInitializedAsync(cancellationToken);

        string normalizedCanon = string.IsNullOrWhiteSpace(canonicalPath)
            ? string.Empty
            : PathFileHelpers.ResolveCanonicalFilePath(canonicalPath);

        var candidates = new List<(string DocId, string DbPath, string StorageDir, string? Canon, string? Sha, long? Size, DateTimeOffset? Mtime)>();
        await using (var conn = registry.OpenSettingsConnection())
        {
            await conn.OpenAsync(cancellationToken);
            await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT DocumentId, DbPath, StorageDirectory, SourceCanonicalPath, SourceSha256, SourceFileSizeBytes, SourceLastWriteTimeUtc
                FROM DocumentRegistry
                ORDER BY IngestedAtUtc DESC;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                string dbPath = reader.GetString(1);
                if (!File.Exists(dbPath))
                    continue;

                DateTimeOffset? mtime = null;
                if (!reader.IsDBNull(6) &&
                    DateTimeOffset.TryParse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDt))
                {
                    mtime = parsedDt;
                }

                candidates.Add((
                    reader.GetString(0),
                    dbPath,
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetInt64(5),
                    mtime));
            }
        }

        // 1. Exact SHA-256 match (highest fidelity)
        if (!string.IsNullOrWhiteSpace(sha256Hash))
        {
            foreach (var c in candidates)
            {
                if (!string.IsNullOrWhiteSpace(c.Sha) &&
                    string.Equals(c.Sha, sha256Hash, StringComparison.OrdinalIgnoreCase))
                {
                    var doc = await SqliteWorkspaceMapper.LoadDocumentAsync(c.DbPath, c.StorageDir, cancellationToken);
                    if (doc is not null && workingDirectoryProvider.FileExists(doc.StoredPdfPath))
                        return new DocumentLookupContext(doc, c.StorageDir, c.DbPath);
                }
            }
        }

        // 2. Canonical path + size/mtime match (only when SHA-256 is unavailable on either side)
        if (!string.IsNullOrWhiteSpace(normalizedCanon) && fileSizeBytes.HasValue && lastWriteTimeUtc.HasValue)
        {
            foreach (var c in candidates)
            {
                if (!string.IsNullOrWhiteSpace(sha256Hash) && !string.IsNullOrWhiteSpace(c.Sha))
                    continue;

                if (!string.IsNullOrWhiteSpace(c.Canon) &&
                    string.Equals(PathFileHelpers.ResolveCanonicalFilePath(c.Canon), normalizedCanon, StringComparison.OrdinalIgnoreCase) &&
                    c.Size.HasValue && c.Size.Value == fileSizeBytes.Value &&
                    c.Mtime.HasValue && Math.Abs((c.Mtime.Value - lastWriteTimeUtc.Value).TotalSeconds) <= 1.0)
                {
                    var doc = await SqliteWorkspaceMapper.LoadDocumentAsync(c.DbPath, c.StorageDir, cancellationToken);
                    if (doc is not null && workingDirectoryProvider.FileExists(doc.StoredPdfPath))
                        return new DocumentLookupContext(doc, c.StorageDir, c.DbPath);
                }
            }
        }

        // 3. Fallback for pre-2.3.0 registry entries whose SourceSha256/SourceCanonicalPath have not yet been backfilled
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c.Sha) || !string.IsNullOrWhiteSpace(c.Canon))
                continue;

            var doc = await SqliteWorkspaceMapper.LoadDocumentAsync(c.DbPath, c.StorageDir, cancellationToken);
            if (doc is null) continue;

            await RegisterDocumentAsync(doc, c.DbPath, cancellationToken);

            bool shaMatch = !string.IsNullOrWhiteSpace(sha256Hash) &&
                            string.Equals(doc.SourceSha256, sha256Hash, StringComparison.OrdinalIgnoreCase);
            bool hasConflictingSha = !string.IsNullOrWhiteSpace(sha256Hash) &&
                                     !string.IsNullOrWhiteSpace(doc.SourceSha256) &&
                                     !shaMatch;
            bool pathMetaMatch = !hasConflictingSha &&
                                 !string.IsNullOrWhiteSpace(normalizedCanon) &&
                                 fileSizeBytes.HasValue && lastWriteTimeUtc.HasValue &&
                                 string.Equals(PathFileHelpers.ResolveCanonicalFilePath(doc.SourceCanonicalPath), normalizedCanon, StringComparison.OrdinalIgnoreCase) &&
                                 doc.SourceFileSizeBytes == fileSizeBytes &&
                                 doc.SourceLastWriteTimeUtc.HasValue &&
                                 Math.Abs((doc.SourceLastWriteTimeUtc.Value - lastWriteTimeUtc.Value).TotalSeconds) <= 1.0;

            if ((shaMatch || pathMetaMatch) && workingDirectoryProvider.FileExists(doc.StoredPdfPath))
                return new DocumentLookupContext(doc, c.StorageDir, c.DbPath);
        }

        return null;
    }

    public async Task DeleteDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        var lookup = await FindDocumentAsync(documentId, cancellationToken);
        if (lookup is null) return;

        if (Directory.Exists(lookup.StorageDirectory))
            _qaOverlayStore.Cleanup(lookup.StorageDirectory);

        WorkspaceArtifactCleaner.TryCleanupWorkspaceArtifacts(
            lookup.StorageDirectory,
            lookup.DatabasePath,
            removeGeneratedImages: true,
            throwOnDatabaseDeleteFailure: true);

        await DeregisterDocumentAsync(documentId, cancellationToken);
    }

    public async Task DiscardWorkspaceDatabaseAsync(string documentId, CancellationToken cancellationToken = default)
    {
        var lookup = await FindDocumentAsync(documentId, cancellationToken);
        await DeregisterDocumentAsync(documentId, cancellationToken);
        if (lookup is null) return;

        WorkspaceArtifactCleaner.TryCleanupWorkspaceArtifacts(
            lookup.StorageDirectory,
            lookup.DatabasePath,
            removeGeneratedImages: false,
            throwOnDatabaseDeleteFailure: false);
    }

    public Task<IReadOnlyList<DocumentTextBlock>?> LoadCachedTextBlocksAsync(string databasePath, CancellationToken cancellationToken = default) =>
        SqliteWorkspaceMapper.LoadTextBlocksAsync(databasePath, cancellationToken);

    public Task SaveCachedTextBlocksAsync(string databasePath, IReadOnlyList<DocumentTextBlock> blocks, CancellationToken cancellationToken = default) =>
        SqliteWorkspaceMapper.SaveTextBlocksAsync(databasePath, blocks, cancellationToken);

    private async Task DeregisterDocumentAsync(string documentId, CancellationToken cancellationToken)
    {
        await registry.EnsureInitializedAsync(cancellationToken);
        await using var conn = registry.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
            conn, tx, "DELETE FROM FigureEntityIndex WHERE DocumentId = $docId;", cancellationToken, ("$docId", documentId));
        await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
            conn, tx, "DELETE FROM DocumentRegistry WHERE DocumentId = $docId;", cancellationToken, ("$docId", documentId));

        await tx.CommitAsync(cancellationToken);
    }

    private static bool IsInsideOrEqualDirectory(string candidateDir, string filterDir)
    {
        var normFilter = Path.GetFullPath(filterDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var filterPrefix = normFilter + Path.DirectorySeparatorChar;
        var normCandidate = Path.GetFullPath(candidateDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parentDir = Path.GetDirectoryName(normCandidate)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? string.Empty;
        return string.Equals(normCandidate, normFilter, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(parentDir, normFilter, StringComparison.OrdinalIgnoreCase) ||
               normCandidate.StartsWith(filterPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record RegistryEntry(string DocumentId, string DbPath, string StorageDirectory);

    private async Task<string?> QueryFigureDocumentIdAsync(string figureId, CancellationToken cancellationToken)
    {
        await using var conn = registry.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DocumentId FROM FigureEntityIndex WHERE FigureId = $figId;";
        cmd.Parameters.AddWithValue("$figId", figureId);
        return await cmd.ExecuteScalarAsync(cancellationToken) as string;
    }

    private async Task<RegistryEntry?> ResolveDocumentEntryAsync(string documentId, CancellationToken cancellationToken)
    {
        await registry.EnsureInitializedAsync(cancellationToken);

        var found = await QueryRegistryEntryAsync(documentId, cancellationToken);
        if (found is not null && File.Exists(found.DbPath)) return found;

        await ScanDirectoryForDocumentsAsync(workingDirectoryProvider.GetCurrentDirectory(), cancellationToken);
        found = await QueryRegistryEntryAsync(documentId, cancellationToken);
        return found is not null && File.Exists(found.DbPath) ? found : null;
    }

    private async Task<RegistryEntry?> QueryRegistryEntryAsync(string documentId, CancellationToken cancellationToken)
    {
        await using var conn = registry.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DocumentId, DbPath, StorageDirectory FROM DocumentRegistry WHERE DocumentId = $docId;";
        cmd.Parameters.AddWithValue("$docId", documentId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new RegistryEntry(reader.GetString(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    private async Task ScanDirectoryForDocumentsAsync(string rootDir, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir)) return;

        await registry.EnsureInitializedAsync(cancellationToken);
        var registeredDbPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var conn = registry.OpenSettingsConnection())
        {
            await conn.OpenAsync(cancellationToken);
            await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DbPath FROM DocumentRegistry;";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                registeredDbPaths.Add(Path.GetFullPath(reader.GetString(0)));
        }

        var enumOpts = new EnumerationOptions { IgnoreInaccessible = true, ReturnSpecialDirectories = false };

        async Task TryRegisterDirAsync(string dir)
        {
            IEnumerable<string> dbFiles;
            try { dbFiles = Directory.EnumerateFiles(dir, "Doc_*.db", enumOpts); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

            foreach (var candidateDb in dbFiles)
            {
                if (registeredDbPaths.Contains(Path.GetFullPath(candidateDb))) continue;
                var doc = await SqliteWorkspaceMapper.LoadDocumentAsync(candidateDb, dir, cancellationToken);
                if (doc is not null) await RegisterDocumentAsync(doc, candidateDb, cancellationToken);
            }
        }

        async Task ScanOneLevelAsync(string baseDir)
        {
            await TryRegisterDirAsync(baseDir);
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(baseDir, "*", enumOpts); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

            foreach (var subDir in subDirs)
                await TryRegisterDirAsync(subDir);
        }

        await ScanOneLevelAsync(rootDir);

        string meloberryMelomgRoot = Path.Combine(rootDir, ".meloberry", "melomg");
        if (Directory.Exists(meloberryMelomgRoot))
            await ScanOneLevelAsync(meloberryMelomgRoot);
    }

    private async Task RegisterDocumentAsync(PdfDocument document, string dbPath, CancellationToken cancellationToken)
    {
        await registry.EnsureInitializedAsync(cancellationToken);
        await using var conn = registry.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
            conn, tx,
            """
            INSERT INTO DocumentRegistry (
                DocumentId, Title, PageCount, FigureCount, ModelName, ConfidenceThreshold, DbPath, StorageDirectory, IngestedAtUtc, WorkspaceMode, VocabPrimaryPrefix,
                SourceCanonicalPath, SourceSha256, SourceFileSizeBytes, SourceLastWriteTimeUtc
            )
            VALUES ($id, $title, $pages, $figs, $model, $conf, $db, $dir, $ts, $mode, $vp, $canon, $srcSha, $srcSize, $srcMtime)
            ON CONFLICT(DocumentId) DO UPDATE SET
                Title = excluded.Title, PageCount = excluded.PageCount, FigureCount = excluded.FigureCount,
                ModelName = excluded.ModelName, ConfidenceThreshold = excluded.ConfidenceThreshold,
                DbPath = excluded.DbPath, StorageDirectory = excluded.StorageDirectory,
                IngestedAtUtc = excluded.IngestedAtUtc, WorkspaceMode = excluded.WorkspaceMode,
                VocabPrimaryPrefix = excluded.VocabPrimaryPrefix,
                SourceCanonicalPath = excluded.SourceCanonicalPath, SourceSha256 = excluded.SourceSha256,
                SourceFileSizeBytes = excluded.SourceFileSizeBytes, SourceLastWriteTimeUtc = excluded.SourceLastWriteTimeUtc;
            """,
            cancellationToken,
            ("$id", document.Id), ("$title", document.Title), ("$pages", document.PageCount),
            ("$figs", document.Figures.Count), ("$model", document.ModelName),
            ("$conf", document.ConfidenceThreshold), ("$db", dbPath), ("$dir", document.WorkingDirectory),
            ("$ts", document.IngestedAtUtc.ToString("O")),
            ("$mode", document.Mode == WorkspaceMode.Project ? "project" : "standard"),
            ("$vp", document.Vocabulary.PrimaryPrefix),
            ("$canon", document.SourceCanonicalPath),
            ("$srcSha", document.SourceSha256),
            ("$srcSize", document.SourceFileSizeBytes),
            ("$srcMtime", document.SourceLastWriteTimeUtc?.ToString("O")));

        await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
            conn, tx, "DELETE FROM FigureEntityIndex WHERE DocumentId = $docId;", cancellationToken, ("$docId", document.Id));

        foreach (var fig in document.Figures)
        {
            await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
                conn, tx, "INSERT INTO FigureEntityIndex (FigureId, DocumentId) VALUES ($figId, $docId);",
                cancellationToken, ("$figId", fig.Id), ("$docId", document.Id));
        }

        await tx.CommitAsync(cancellationToken);
    }
}
