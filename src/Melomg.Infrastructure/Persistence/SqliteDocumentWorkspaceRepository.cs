using System.Globalization;
using System.Text.Json;
using Melomg.Application.Abstractions;
using Melomg.Domain.Documents;
using Melomg.Infrastructure.Serialization;
using Microsoft.Data.Sqlite;

namespace Melomg.Infrastructure.Persistence;

public sealed class SqliteDocumentWorkspaceRepository(
    SqliteModelSettingsRepository registry,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IQaOverlayStore? qaOverlayStore = null) : IDocumentWorkspaceRepository
{
    private readonly IQaOverlayStore _qaOverlayStore = qaOverlayStore ?? new FileSystemQaOverlayStore();
    private static readonly (string Name, string Definition)[] MetaOptionalColumns =
    [
        ("WorkspaceMode", "TEXT NOT NULL DEFAULT 'standard'"),
        ("RetainDatabase", "INTEGER NOT NULL DEFAULT 0"),
        ("VocabPrimaryPrefix", "TEXT NULL"),
        ("VocabPrefixesJson", "TEXT NULL"),
        ("VocabNumberingStyle", "TEXT NOT NULL DEFAULT 'none'"),
        ("SourceCanonicalPath", "TEXT NULL"),
        ("SourceSha256", "TEXT NULL"),
        ("SourceFileSizeBytes", "INTEGER NULL"),
        ("SourceLastWriteTimeUtc", "TEXT NULL")
    ];

    private static readonly (string Name, string Definition)[] FigureOptionalColumns =
    [
        ("CaptionBboxX", "REAL NULL"),
        ("CaptionBboxY", "REAL NULL"),
        ("CaptionBboxW", "REAL NULL"),
        ("CaptionBboxH", "REAL NULL"),
        ("VocabPrefix", "TEXT NULL"),
        ("FigureNumber", "TEXT NULL"),
        ("NormalizedNumber", "TEXT NULL")
    ];

    public Task CreateDocumentAsync(PdfDocument document, CancellationToken cancellationToken = default) =>
        SaveDocumentAsync(document, cancellationToken);

    public async Task SaveDocumentAsync(PdfDocument document, CancellationToken cancellationToken = default)
    {
        var dbPath = Path.Combine(document.WorkingDirectory, $"{document.Id}.db");
        Directory.CreateDirectory(document.WorkingDirectory);
        Directory.CreateDirectory(Path.Combine(document.WorkingDirectory, "figures"));

        await using (var conn = OpenWorkspaceConnection(dbPath))
        {
            await conn.OpenAsync(cancellationToken);
            await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
            await EnsureWorkspaceSchemaAsync(conn, cancellationToken);

            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);
            await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
                conn, tx,
                "DELETE FROM DocumentFigureMasks; DELETE FROM DocumentFigures; DELETE FROM DocumentPages; DELETE FROM DocumentMeta;",
                cancellationToken);

            await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
                conn, tx,
                """
                INSERT INTO DocumentMeta (
                    Id, Title, SourcePdfPath, StoredPdfPath, Sha256Hash, ModelName, ConfidenceThreshold,
                    IngestedAtUtc, ActiveFigureId, WorkspaceMode, RetainDatabase,
                    VocabPrimaryPrefix, VocabPrefixesJson, VocabNumberingStyle,
                    SourceCanonicalPath, SourceSha256, SourceFileSizeBytes, SourceLastWriteTimeUtc
                ) VALUES ($id, $title, $src, $stored, $sha, $model, $conf, $ts, $active, $mode, $retain, $vp, $vps, $vs, $canon, $srcSha, $srcSize, $srcMtime);
                """,
                cancellationToken,
                ("$id", document.Id), ("$title", document.Title), ("$src", document.SourcePdfPath),
                ("$stored", document.StoredPdfPath), ("$sha", document.Sha256Hash), ("$model", document.ModelName),
                ("$conf", document.ConfidenceThreshold), ("$ts", document.IngestedAtUtc.ToString("O")),
                ("$active", document.ActiveFigureId),
                ("$mode", document.Mode == WorkspaceMode.Project ? "project" : "standard"),
                ("$retain", document.RetainDatabase ? 1 : 0),
                ("$vp", document.Vocabulary.PrimaryPrefix),
                ("$vps", JsonSerializer.Serialize(document.Vocabulary.DetectedPrefixes, ModelSettingsJsonContext.Default.IReadOnlyListString)),
                ("$vs", document.Vocabulary.NumberingStyle),
                ("$canon", document.SourceCanonicalPath),
                ("$srcSha", document.SourceSha256),
                ("$srcSize", document.SourceFileSizeBytes),
                ("$srcMtime", document.SourceLastWriteTimeUtc?.ToString("O")));

            foreach (var p in document.Pages)
            {
                await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
                    conn, tx,
                    "INSERT INTO DocumentPages (PageNumber, WidthPts, HeightPts, RotationDegrees) VALUES ($num, $w, $h, $rot);",
                    cancellationToken,
                    ("$num", p.PageNumber), ("$w", p.WidthPts), ("$h", p.HeightPts), ("$rot", p.RotationDegrees));
            }

            foreach (var f in document.Figures)
            {
                await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
                    conn, tx,
                    """
                    INSERT INTO DocumentFigures (
                        Id, SortIndex, PageNumber, PageFigureIndex, Category, BboxX, BboxY, BboxW, BboxH,
                        Confidence, Caption, Label, Source, LastExtractedPath,
                        CaptionBboxX, CaptionBboxY, CaptionBboxW, CaptionBboxH,
                        VocabPrefix, FigureNumber, NormalizedNumber
                    ) VALUES ($id, $idx, $page, $pidx, $cat, $x, $y, $w, $h, $conf, $cap, $lbl, $src, $ext, $cx, $cy, $cw, $ch, $vpref, $fnum, $nn);
                    """,
                    cancellationToken,
                    ("$id", f.Id), ("$idx", f.Index), ("$page", f.PageNumber), ("$pidx", f.PageFigureIndex),
                    ("$cat", f.Category.ToString().ToLowerInvariant()), ("$x", f.BoundingBox.X), ("$y", f.BoundingBox.Y),
                    ("$w", f.BoundingBox.Width), ("$h", f.BoundingBox.Height), ("$conf", f.Confidence),
                    ("$cap", f.Caption), ("$lbl", f.Label), ("$src", DocumentFigure.FormatSourceTag(f.Source)),
                    ("$ext", f.LastExtractedPath), ("$cx", f.CaptionBoundingBox?.X), ("$cy", f.CaptionBoundingBox?.Y),
                    ("$cw", f.CaptionBoundingBox?.Width), ("$ch", f.CaptionBoundingBox?.Height),
                    ("$vpref", f.VocabPrefix), ("$fnum", f.FigureNumber), ("$nn", f.NormalizedNumber));

                foreach (var m in f.LabelMasks)
                {
                    await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
                        conn, tx,
                        """
                        INSERT INTO DocumentFigureMasks (
                            FigureId, MaskIndex, BboxX, BboxY, BboxW, BboxH, LabelText, Style, ColorHex
                        ) VALUES ($figId, $idx, $x, $y, $w, $h, $txt, $style, $color);
                        """,
                        cancellationToken,
                        ("$figId", f.Id), ("$idx", m.Index), ("$x", m.BoundingBox.X), ("$y", m.BoundingBox.Y),
                        ("$w", m.BoundingBox.Width), ("$h", m.BoundingBox.Height), ("$txt", m.LabelText),
                        ("$style", FigureLabelMask.FormatStyle(m.Style)), ("$color", m.ColorHex));
                }
            }

            await tx.CommitAsync(cancellationToken);
        }

        await RegisterDocumentAsync(document, dbPath, cancellationToken);
    }

    public async Task<DocumentLookupContext?> FindDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        var entry = await ResolveDocumentEntryAsync(documentId, cancellationToken);
        if (entry is null) return null;

        var doc = await LoadDocumentAsync(entry.DbPath, entry.StorageDirectory, cancellationToken);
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
            var doc = await LoadDocumentAsync(dbPath, fullDir, cancellationToken);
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
            var doc = await LoadDocumentAsync(candidateDb, subDir, cancellationToken);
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
                    var doc = await LoadDocumentAsync(c.DbPath, c.StorageDir, cancellationToken);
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
                    var doc = await LoadDocumentAsync(c.DbPath, c.StorageDir, cancellationToken);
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

            var doc = await LoadDocumentAsync(c.DbPath, c.StorageDir, cancellationToken);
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

        SqliteConnection.ClearAllPools();

        if (Directory.Exists(lookup.StorageDirectory))
            _qaOverlayStore.Cleanup(lookup.StorageDirectory);

        TryCleanupWorkspaceArtifacts(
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

        SqliteConnection.ClearAllPools();
        TryCleanupWorkspaceArtifacts(
            lookup.StorageDirectory,
            lookup.DatabasePath,
            removeGeneratedImages: false,
            throwOnDatabaseDeleteFailure: false);
    }

    private static void TryCleanupWorkspaceArtifacts(
        string storageDirectory,
        string databasePath,
        bool removeGeneratedImages,
        bool throwOnDatabaseDeleteFailure)
    {
        if (!Directory.Exists(storageDirectory) && !File.Exists(databasePath))
            return;

        if (File.Exists(databasePath))
            TryDeleteDatabaseFileWithRetry(databasePath, throwOnFailure: throwOnDatabaseDeleteFailure);

        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            string sidecar = databasePath + suffix;
            if (File.Exists(sidecar))
                TryDeleteDatabaseFileWithRetry(sidecar, throwOnFailure: false);
        }

        var qaManifest = Path.Combine(storageDirectory, ".qa_overlays");
        TryDeleteFileSilent(qaManifest);

        foreach (var subName in new[] { "pages", "qa_overlay" })
        {
            string subDir = Path.Combine(storageDirectory, subName);
            if (!Directory.Exists(subDir)) continue;
            if (removeGeneratedImages)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(subDir, "page_*.*"))
                        TryDeleteFileSilent(f);
                }
                catch { }
            }
            TryDeleteEmptyDirectorySilent(subDir);
        }

        var figuresDir = Path.Combine(storageDirectory, "figures");
        if (Directory.Exists(figuresDir))
        {
            if (removeGeneratedImages)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(figuresDir))
                    {
                        string name = Path.GetFileName(f);
                        if (name.StartsWith("fig_", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Fig_", StringComparison.Ordinal) ||
                            string.Equals(name, "manifest.json", StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeleteFileSilent(f);
                        }
                    }
                }
                catch { }
            }
            TryDeleteEmptyDirectorySilent(figuresDir);
        }

        // Delete containing folder ONLY if completely empty — never deletes user PDFs or unrelated files.
        TryDeleteEmptyDirectorySilent(storageDirectory);
    }

    private static void TryDeleteDatabaseFileWithRetry(string filePath, bool throwOnFailure)
    {
        const int maxAttempts = 6;
        Exception? lastError = null;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                if (!File.Exists(filePath)) return;
                File.SetAttributes(filePath, FileAttributes.Normal);
                File.Delete(filePath);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                if (attempt < maxAttempts)
                {
                    SqliteConnection.ClearAllPools();
                    Thread.Sleep(25 * attempt);
                }
            }
        }

        if (throwOnFailure && File.Exists(filePath))
            throw new IOException($"Failed to delete workspace database '{filePath}': {lastError?.Message}", lastError);
    }

    private static void TryDeleteFileSilent(string path) => PathFileHelpers.TryDeleteFileSilent(path);

    private static void TryDeleteEmptyDirectorySilent(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path, recursive: false);
        }
        catch { }
    }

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
                var doc = await LoadDocumentAsync(candidateDb, dir, cancellationToken);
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

    private static async Task<PdfDocument?> LoadDocumentAsync(string dbPath, string storageDirectory, CancellationToken cancellationToken)
    {
        if (!File.Exists(dbPath)) return null;

        try
        {
            await using var conn = OpenWorkspaceConnection(dbPath);
            await conn.OpenAsync(cancellationToken);
            await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);

            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                await using var reader = await checkCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    tables.Add(reader.GetString(0));
            }
            if (!tables.Contains("DocumentMeta")) return null;

            var metaCols = await SqliteModelSettingsRepository.GetTableColumnsAsync(conn, "DocumentMeta", cancellationToken);
            var figCols = tables.Contains("DocumentFigures")
                ? await SqliteModelSettingsRepository.GetTableColumnsAsync(conn, "DocumentFigures", cancellationToken)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            bool missingMeta = MetaOptionalColumns.Any(c => !metaCols.Contains(c.Name));
            bool missingFig = tables.Contains("DocumentFigures") && FigureOptionalColumns.Any(c => !figCols.Contains(c.Name));

            if (missingMeta || missingFig)
            {
                try
                {
                    await EnsureColumnsAsyncCompat(conn, cancellationToken);
                    metaCols = await SqliteModelSettingsRepository.GetTableColumnsAsync(conn, "DocumentMeta", cancellationToken);
                    if (tables.Contains("DocumentFigures"))
                        figCols = await SqliteModelSettingsRepository.GetTableColumnsAsync(conn, "DocumentFigures", cancellationToken);
                }
                catch (SqliteException)
                {
                    // Read-only SQLite database: proceed using the existing schema columns without ALTER TABLE.
                }
            }

            return await LoadDocumentFromOpenConnectionAsync(conn, storageDirectory, tables, metaCols, figCols, cancellationToken);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<PdfDocument?> LoadDocumentFromOpenConnectionAsync(
        SqliteConnection conn,
        string storageDirectory,
        HashSet<string> tables,
        HashSet<string> metaCols,
        HashSet<string> figCols,
        CancellationToken cancellationToken)
    {
        string id, title, sourcePdf, storedPdf, sha256, modelName;
        double conf;
        DateTimeOffset ingestedAt;
        string? activeFigId;
        WorkspaceMode workspaceMode;
        bool retainDatabase;
        List<string> scannedVocabPrefixes = [];
        string? sourceCanonicalPath = null;
        string? sourceSha256 = null;
        long? sourceFileSizeBytes = null;
        DateTimeOffset? sourceLastWriteTimeUtc = null;

        static string ColExpr(HashSet<string> cols, string colName) => cols.Contains(colName) ? colName : "NULL";

        await using (var metaCmd = conn.CreateCommand())
        {
            metaCmd.CommandText =
                $"""
                SELECT Id, Title, SourcePdfPath, StoredPdfPath, Sha256Hash, ModelName, ConfidenceThreshold, IngestedAtUtc,
                       {ColExpr(metaCols, "ActiveFigureId")},
                       {ColExpr(metaCols, "WorkspaceMode")},
                       {ColExpr(metaCols, "RetainDatabase")},
                       {ColExpr(metaCols, "VocabPrimaryPrefix")},
                       {ColExpr(metaCols, "VocabPrefixesJson")},
                       {ColExpr(metaCols, "SourceCanonicalPath")},
                       {ColExpr(metaCols, "SourceSha256")},
                       {ColExpr(metaCols, "SourceFileSizeBytes")},
                       {ColExpr(metaCols, "SourceLastWriteTimeUtc")}
                FROM DocumentMeta LIMIT 1;
                """;
            await using var reader = await metaCmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;

            id = reader.GetString(0);
            title = reader.GetString(1);
            sourcePdf = reader.GetString(2);
            storedPdf = reader.GetString(3);
            if (!File.Exists(storedPdf))
            {
                string localNamedPdf = Path.Combine(storageDirectory, Path.GetFileName(storedPdf));
                string localPdf = Path.Combine(storageDirectory, "source.pdf");
                storedPdf = File.Exists(localNamedPdf) ? localNamedPdf : (File.Exists(localPdf) ? localPdf : storedPdf);
            }
            sha256 = reader.GetString(4);
            modelName = reader.GetString(5);
            conf = reader.GetDouble(6);
            ingestedAt = DateTimeOffset.TryParse(reader.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                ? dt
                : DateTimeOffset.UtcNow;
            activeFigId = reader.IsDBNull(8) ? null : reader.GetString(8);
            workspaceMode = string.Equals(reader.IsDBNull(9) ? "standard" : reader.GetString(9), "project", StringComparison.OrdinalIgnoreCase)
                ? WorkspaceMode.Project
                : WorkspaceMode.Standard;
            retainDatabase = !reader.IsDBNull(10) && reader.GetInt32(10) != 0;

            if (!reader.IsDBNull(12))
            {
                try
                {
                    var parsedPrefixes = JsonSerializer.Deserialize(reader.GetString(12), ModelSettingsJsonContext.Default.ListString);
                    if (parsedPrefixes is { Count: > 0 })
                        scannedVocabPrefixes.AddRange(parsedPrefixes);
                }
                catch { }
            }
            if (scannedVocabPrefixes.Count == 0 && !reader.IsDBNull(11) && !string.IsNullOrWhiteSpace(reader.GetString(11)))
                scannedVocabPrefixes.Add(reader.GetString(11));

            sourceCanonicalPath = reader.IsDBNull(13) ? null : reader.GetString(13);
            sourceSha256 = reader.IsDBNull(14) ? null : reader.GetString(14);
            sourceFileSizeBytes = reader.IsDBNull(15) ? null : reader.GetInt64(15);
            if (!reader.IsDBNull(16) &&
                DateTimeOffset.TryParse(reader.GetString(16), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedMtime))
            {
                sourceLastWriteTimeUtc = parsedMtime;
            }
        }

        var pages = new List<PdfPageInfo>();
        if (tables.Contains("DocumentPages"))
        {
            await using var pagesCmd = conn.CreateCommand();
            pagesCmd.CommandText = "SELECT PageNumber, WidthPts, HeightPts, RotationDegrees FROM DocumentPages ORDER BY PageNumber ASC;";
            await using var reader = await pagesCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                pages.Add(new PdfPageInfo(reader.GetInt32(0), reader.GetDouble(1), reader.GetDouble(2), reader.GetInt32(3)));
        }

        var masksByFigure = new Dictionary<string, List<FigureLabelMask>>(StringComparer.Ordinal);
        if (tables.Contains("DocumentFigureMasks"))
        {
            await using var masksCmd = conn.CreateCommand();
            masksCmd.CommandText = "SELECT FigureId, MaskIndex, BboxX, BboxY, BboxW, BboxH, LabelText, Style, ColorHex FROM DocumentFigureMasks ORDER BY FigureId ASC, MaskIndex ASC;";
            await using var reader = await masksCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                string figId = reader.GetString(0);
                if (!masksByFigure.TryGetValue(figId, out var list))
                    masksByFigure[figId] = list = [];

                FigureLabelMask.TryParseStyle(reader.GetString(7), out var style);
                list.Add(new FigureLabelMask(
                    reader.GetInt32(1),
                    new BoundingBox(reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5)),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    style,
                    reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
        }

        var figures = new List<DocumentFigure>();
        if (tables.Contains("DocumentFigures"))
        {
            await using var figsCmd = conn.CreateCommand();
            figsCmd.CommandText =
                $"""
                SELECT Id, SortIndex, PageNumber, PageFigureIndex, Category, BboxX, BboxY, BboxW, BboxH,
                       Confidence, Caption, Label, Source, LastExtractedPath,
                       {ColExpr(figCols, "CaptionBboxX")},
                       {ColExpr(figCols, "CaptionBboxY")},
                       {ColExpr(figCols, "CaptionBboxW")},
                       {ColExpr(figCols, "CaptionBboxH")},
                       {ColExpr(figCols, "VocabPrefix")},
                       {ColExpr(figCols, "FigureNumber")},
                       {ColExpr(figCols, "NormalizedNumber")}
                FROM DocumentFigures ORDER BY SortIndex ASC;
                """;
            await using var reader = await figsCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                // Skip legacy non-image/diagram rows (e.g., table, formula) structurally
                if (!DocumentFigure.TryParseCategory(reader.GetString(4), out var category))
                    continue;

                string figId = reader.GetString(0);
                DocumentFigure.TryParseDetectionSource(reader.GetString(12), out var source);
                var bbox = new BoundingBox(reader.GetDouble(5), reader.GetDouble(6), reader.GetDouble(7), reader.GetDouble(8));
                BoundingBox? captionBox = !reader.IsDBNull(14) && !reader.IsDBNull(15) && !reader.IsDBNull(16) && !reader.IsDBNull(17)
                    ? new BoundingBox(reader.GetDouble(14), reader.GetDouble(15), reader.GetDouble(16), reader.GetDouble(17))
                    : null;

                masksByFigure.TryGetValue(figId, out var figMasks);
                figures.Add(DocumentFigure.Rehydrate(
                    figId, id, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), category, bbox,
                    reader.GetDouble(9), reader.IsDBNull(10) ? null : reader.GetString(10), reader.GetString(11),
                    source, reader.IsDBNull(13) ? null : reader.GetString(13), captionBox, figMasks,
                    reader.IsDBNull(18) ? null : reader.GetString(18),
                    reader.IsDBNull(19) ? null : reader.GetString(19),
                    reader.IsDBNull(20) ? null : reader.GetString(20)));
            }
        }

        return PdfDocument.Rehydrate(
            id, title, sourcePdf, storedPdf, sha256, storageDirectory, modelName, conf,
            ingestedAt, activeFigId, pages, figures, workspaceMode, retainDatabase, scannedVocabPrefixes,
            sourceCanonicalPath, sourceSha256, sourceFileSizeBytes, sourceLastWriteTimeUtc);
    }

    private static SqliteConnection OpenWorkspaceConnection(string dbPath) =>
        new($"Data Source={dbPath};Pooling=False;Default Timeout=5");

    private static async Task EnsureColumnsAsyncCompat(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await SqliteModelSettingsRepository.EnsureColumnsAsync(conn, "DocumentMeta", MetaOptionalColumns, cancellationToken);
        await SqliteModelSettingsRepository.EnsureColumnsAsync(conn, "DocumentFigures", FigureOptionalColumns, cancellationToken);
    }

    private static async Task EnsureWorkspaceSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
            conn, null,
            """
            CREATE TABLE IF NOT EXISTS DocumentMeta (
                Id TEXT PRIMARY KEY, Title TEXT NOT NULL, SourcePdfPath TEXT NOT NULL, StoredPdfPath TEXT NOT NULL,
                Sha256Hash TEXT NOT NULL, ModelName TEXT NOT NULL, ConfidenceThreshold REAL NOT NULL,
                IngestedAtUtc TEXT NOT NULL, ActiveFigureId TEXT NULL,
                WorkspaceMode TEXT NOT NULL DEFAULT 'standard', RetainDatabase INTEGER NOT NULL DEFAULT 0,
                VocabPrimaryPrefix TEXT NULL, VocabPrefixesJson TEXT NULL, VocabNumberingStyle TEXT NOT NULL DEFAULT 'none',
                SourceCanonicalPath TEXT NULL, SourceSha256 TEXT NULL, SourceFileSizeBytes INTEGER NULL, SourceLastWriteTimeUtc TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS DocumentPages (
                PageNumber INTEGER PRIMARY KEY, WidthPts REAL NOT NULL, HeightPts REAL NOT NULL, RotationDegrees INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS DocumentFigures (
                Id TEXT PRIMARY KEY, SortIndex INTEGER NOT NULL, PageNumber INTEGER NOT NULL, PageFigureIndex INTEGER NOT NULL,
                Category TEXT NOT NULL, BboxX REAL NOT NULL, BboxY REAL NOT NULL, BboxW REAL NOT NULL, BboxH REAL NOT NULL,
                Confidence REAL NOT NULL, Caption TEXT NULL, Label TEXT NOT NULL, Source TEXT NOT NULL, LastExtractedPath TEXT NULL,
                CaptionBboxX REAL NULL, CaptionBboxY REAL NULL, CaptionBboxW REAL NULL, CaptionBboxH REAL NULL,
                VocabPrefix TEXT NULL, FigureNumber TEXT NULL, NormalizedNumber TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS DocumentFigureMasks (
                FigureId TEXT NOT NULL, MaskIndex INTEGER NOT NULL, BboxX REAL NOT NULL, BboxY REAL NOT NULL,
                BboxW REAL NOT NULL, BboxH REAL NOT NULL, LabelText TEXT NULL, Style TEXT NOT NULL, ColorHex TEXT NULL,
                PRIMARY KEY (FigureId, MaskIndex)
            );
            """,
            cancellationToken);

        await EnsureColumnsAsyncCompat(conn, cancellationToken);
    }
}
