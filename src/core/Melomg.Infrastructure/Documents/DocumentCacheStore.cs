using Melomg.Application.Documents;
using Melomg.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Melomg.Infrastructure.Documents;

public sealed class DocumentCacheStore(
    MelomgStorageOptions options,
    SqliteSettingsDatabase settingsDb,
    IQaOverlayStore qaOverlayStore) : IDocumentCacheStore
{
    internal static readonly TimeSpan DefaultOrphanTempMinAge = TimeSpan.FromMinutes(10);

    public string GetDocumentCacheRootDirectory() => options.DocumentCacheDirectory;

    public async Task<CacheStatusDto> GetCacheStatusAsync(CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);

        int cachedDocCount = 0;
        long totalBytes = 0;

        if (Directory.Exists(options.DocumentCacheDirectory))
        {
            foreach (var docDir in Directory.EnumerateDirectories(options.DocumentCacheDirectory, "Doc_*"))
            {
                cachedDocCount++;
                totalBytes += ComputeDirectoryBytes(docDir);
            }
        }

        int orphanTempCount = 0;
        foreach (var tempDir in EnumerateOrphanTempDirectories(DefaultOrphanTempMinAge))
        {
            orphanTempCount++;
            totalBytes += ComputeDirectoryBytes(tempDir);
        }

        int staleRegistryCount = 0;
        await using (var conn = settingsDb.OpenSettingsConnection())
        {
            await conn.OpenAsync(cancellationToken);
            await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DbPath, SourceCanonicalPath FROM DocumentRegistry;";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                string dbPath = reader.GetString(0);
                string? sourcePath = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (!File.Exists(dbPath) || (!string.IsNullOrWhiteSpace(sourcePath) && !File.Exists(sourcePath)))
                    staleRegistryCount++;
            }
        }

        return new CacheStatusDto(cachedDocCount, orphanTempCount, staleRegistryCount, totalBytes, options.DocumentCacheDirectory);
    }

    public async Task<CacheClearResultDto> ClearCacheAsync(bool includeProjects = false, CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);

        int removedDocs = 0;
        int removedTempDirs = 0;
        int prunedRegistry = 0;
        long freedBytes = 0;
        var docIdsToDeregister = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var registeredEntries = new List<(string DocId, string DbPath, string StorageDir, string Mode, string? SourcePath)>();
        await using (var conn = settingsDb.OpenSettingsConnection())
        {
            await conn.OpenAsync(cancellationToken);
            await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DocumentId, DbPath, StorageDirectory, WorkspaceMode, SourceCanonicalPath FROM DocumentRegistry;";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                registeredEntries.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? "standard" : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4)));
            }
        }

        string cacheDocsRoot = Path.GetFullPath(options.DocumentCacheDirectory);
        foreach (var entry in registeredEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(entry.DbPath))
            {
                docIdsToDeregister.Add(entry.DocId);
                prunedRegistry++;
                continue;
            }

            bool isProject = string.Equals(entry.Mode, "project", StringComparison.OrdinalIgnoreCase);
            bool insideCache = IsInsideDirectory(entry.StorageDir, cacheDocsRoot);
            bool sourceMissing = !string.IsNullOrWhiteSpace(entry.SourcePath) && !File.Exists(entry.SourcePath);

            if ((!isProject && (insideCache || sourceMissing)) || (includeProjects && isProject))
            {
                long bytesBefore = ComputeDirectoryBytes(entry.StorageDir);
                qaOverlayStore.Cleanup(entry.StorageDir);
                WorkspaceArtifactCleaner.TryCleanupWorkspaceArtifacts(
                    entry.StorageDir,
                    entry.DbPath,
                    removeGeneratedImages: !isProject,
                    throwOnDatabaseDeleteFailure: false);
                if (!File.Exists(entry.DbPath))
                {
                    long bytesAfter = ComputeDirectoryBytes(entry.StorageDir);
                    if (sourceMissing && !insideCache)
                        prunedRegistry++;
                    else
                        removedDocs++;
                    freedBytes += Math.Max(0, bytesBefore - bytesAfter);
                    docIdsToDeregister.Add(entry.DocId);
                }
            }
        }

        // Also clean any unregistered Doc_* folders inside cache/docs/
        if (Directory.Exists(cacheDocsRoot))
        {
            foreach (var docDir in Directory.EnumerateDirectories(cacheDocsRoot, "Doc_*"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                long dirBytes = ComputeDirectoryBytes(docDir);
                string docName = Path.GetFileName(docDir);
                string dbPath = Path.Combine(docDir, $"{docName}.db");
                qaOverlayStore.Cleanup(docDir);
                WorkspaceArtifactCleaner.TryCleanupWorkspaceArtifacts(
                    docDir,
                    dbPath,
                    removeGeneratedImages: true,
                    throwOnDatabaseDeleteFailure: false);
                if (!Directory.Exists(docDir))
                {
                    removedDocs++;
                    freedBytes += dirBytes;
                }
            }
        }

        foreach (var tempDir in EnumerateOrphanTempDirectories(DefaultOrphanTempMinAge))
        {
            cancellationToken.ThrowIfCancellationRequested();
            long bytes = ComputeDirectoryBytes(tempDir);
            try
            {
                Directory.Delete(tempDir, recursive: true);
                removedTempDirs++;
                freedBytes += bytes;
            }
            catch { }
        }

        if (docIdsToDeregister.Count > 0)
        {
            await using var conn = settingsDb.OpenSettingsConnection();
            await conn.OpenAsync(cancellationToken);
            await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);
            foreach (var docId in docIdsToDeregister)
            {
                await SqliteSettingsDatabase.ExecuteNonQueryAsync(
                    conn, tx, "DELETE FROM FigureEntityIndex WHERE DocumentId = $docId;", cancellationToken, ("$docId", docId));
                await SqliteSettingsDatabase.ExecuteNonQueryAsync(
                    conn, tx, "DELETE FROM DocumentRegistry WHERE DocumentId = $docId;", cancellationToken, ("$docId", docId));
            }
            await tx.CommitAsync(cancellationToken);
        }

        return new CacheClearResultDto(removedDocs, removedTempDirs, prunedRegistry, freedBytes, options.DocumentCacheDirectory);
    }

    private static IEnumerable<string> EnumerateOrphanTempDirectories(TimeSpan minAge)
    {
        try
        {
            string tempRoot = Path.GetTempPath();
            if (!Directory.Exists(tempRoot)) return [];
            var cutoffUtc = DateTime.UtcNow - minAge;
            return Directory.EnumerateDirectories(tempRoot, "melomg_oneshot_*")
                .Where(dir =>
                {
                    try { return Directory.GetLastWriteTimeUtc(dir) <= cutoffUtc; }
                    catch { return false; }
                })
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static bool IsInsideDirectory(string candidatePath, string rootDir)
    {
        string fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullCand = Path.GetFullPath(candidatePath);
        return fullCand.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static long ComputeDirectoryBytes(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return 0;
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }
}
