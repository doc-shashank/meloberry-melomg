using System.Globalization;
using System.Text.Json;
using Melomg.Domain.Documents;
using Melomg.Infrastructure.Serialization;
using Microsoft.Data.Sqlite;

namespace Melomg.Infrastructure.Persistence;

internal static class SqliteWorkspaceMapper
{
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

    private static readonly (string Name, string Definition)[] MaskOptionalColumns =
    [
        ("PolygonJson", "TEXT NULL")
    ];

    internal static SqliteConnection OpenWorkspaceConnection(string dbPath) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());

    internal static async Task EnsureWorkspaceSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken)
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
                PolygonJson TEXT NULL,
                PRIMARY KEY (FigureId, MaskIndex)
            );
            CREATE TABLE IF NOT EXISTS DocumentTextBlocks (
                BlockIndex INTEGER PRIMARY KEY,
                PageNumber INTEGER NOT NULL,
                Kind TEXT NOT NULL,
                HeadingLevel INTEGER NULL,
                Text TEXT NOT NULL,
                BboxX REAL NOT NULL,
                BboxY REAL NOT NULL,
                BboxW REAL NOT NULL,
                BboxH REAL NOT NULL,
                FontSize REAL NOT NULL,
                IsBold INTEGER NOT NULL DEFAULT 0,
                IsItalic INTEGER NOT NULL DEFAULT 0
            );
            """,
            cancellationToken);

        await EnsureColumnsAsyncCompat(conn, cancellationToken);
    }

    internal static async Task EnsureColumnsAsyncCompat(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await SqliteModelSettingsRepository.EnsureColumnsAsync(conn, "DocumentMeta", MetaOptionalColumns, cancellationToken);
        await SqliteModelSettingsRepository.EnsureColumnsAsync(conn, "DocumentFigures", FigureOptionalColumns, cancellationToken);
        await SqliteModelSettingsRepository.EnsureColumnsAsync(conn, "DocumentFigureMasks", MaskOptionalColumns, cancellationToken);
    }

    internal static async Task WriteDocumentAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        PdfDocument document,
        CancellationToken cancellationToken)
    {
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
            ("$active", DBNull.Value),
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
                string? polyJson = m.Polygon is { Points.Count: >= 3 }
                    ? JsonSerializer.Serialize(m.Polygon.Points, ModelSettingsJsonContext.Default.IReadOnlyListPdfPoint)
                    : null;
                await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
                    conn, tx,
                    """
                    INSERT INTO DocumentFigureMasks (
                        FigureId, MaskIndex, BboxX, BboxY, BboxW, BboxH, LabelText, Style, ColorHex, PolygonJson
                    ) VALUES ($figId, $idx, $x, $y, $w, $h, $txt, $style, $color, $poly);
                    """,
                    cancellationToken,
                    ("$figId", f.Id), ("$idx", m.Index), ("$x", m.BoundingBox.X), ("$y", m.BoundingBox.Y),
                    ("$w", m.BoundingBox.Width), ("$h", m.BoundingBox.Height), ("$txt", m.LabelText),
                    ("$style", FigureLabelMask.FormatStyle(m.Style)), ("$color", m.ColorHex), ("$poly", polyJson));
            }
        }
    }

    internal static async Task<PdfDocument?> LoadDocumentAsync(string dbPath, string storageDirectory, CancellationToken cancellationToken)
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

            var maskCols = tables.Contains("DocumentFigureMasks")
                ? await SqliteModelSettingsRepository.GetTableColumnsAsync(conn, "DocumentFigureMasks", cancellationToken)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            bool missingMeta = MetaOptionalColumns.Any(c => !metaCols.Contains(c.Name));
            bool missingFig = tables.Contains("DocumentFigures") && FigureOptionalColumns.Any(c => !figCols.Contains(c.Name));
            bool missingMask = tables.Contains("DocumentFigureMasks") && MaskOptionalColumns.Any(c => !maskCols.Contains(c.Name));

            if (missingMeta || missingFig || missingMask)
            {
                try
                {
                    await EnsureColumnsAsyncCompat(conn, cancellationToken);
                    metaCols = await SqliteModelSettingsRepository.GetTableColumnsAsync(conn, "DocumentMeta", cancellationToken);
                    if (tables.Contains("DocumentFigures"))
                        figCols = await SqliteModelSettingsRepository.GetTableColumnsAsync(conn, "DocumentFigures", cancellationToken);
                    if (tables.Contains("DocumentFigureMasks"))
                        maskCols = await SqliteModelSettingsRepository.GetTableColumnsAsync(conn, "DocumentFigureMasks", cancellationToken);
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

    internal static async Task<PdfDocument?> LoadDocumentFromOpenConnectionAsync(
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
            workspaceMode = string.Equals(reader.IsDBNull(8) ? "standard" : reader.GetString(8), "project", StringComparison.OrdinalIgnoreCase)
                ? WorkspaceMode.Project
                : WorkspaceMode.Standard;
            retainDatabase = !reader.IsDBNull(9) && reader.GetInt32(9) != 0;

            if (!reader.IsDBNull(11))
            {
                try
                {
                    var parsedPrefixes = JsonSerializer.Deserialize(reader.GetString(11), ModelSettingsJsonContext.Default.ListString);
                    if (parsedPrefixes is { Count: > 0 })
                        scannedVocabPrefixes.AddRange(parsedPrefixes);
                }
                catch { }
            }
            if (scannedVocabPrefixes.Count == 0 && !reader.IsDBNull(10) && !string.IsNullOrWhiteSpace(reader.GetString(10)))
                scannedVocabPrefixes.Add(reader.GetString(10));

            sourceCanonicalPath = reader.IsDBNull(12) ? null : reader.GetString(12);
            sourceSha256 = reader.IsDBNull(13) ? null : reader.GetString(13);
            sourceFileSizeBytes = reader.IsDBNull(14) ? null : reader.GetInt64(14);
            if (!reader.IsDBNull(15) &&
                DateTimeOffset.TryParse(reader.GetString(15), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedMtime))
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
                PolygonRegion? polygon = null;
                if (reader.FieldCount > 9 && !reader.IsDBNull(9))
                {
                    try
                    {
                        var pts = JsonSerializer.Deserialize(reader.GetString(9), ModelSettingsJsonContext.Default.ListPdfPoint);
                        if (pts is { Count: >= 3 })
                            polygon = new PolygonRegion(pts);
                    }
                    catch { }
                }
                list.Add(new FigureLabelMask(
                    reader.GetInt32(1),
                    new BoundingBox(reader.GetDouble(2), reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5)),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    style,
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    polygon));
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
            ingestedAt, pages, figures, workspaceMode, retainDatabase, scannedVocabPrefixes,
            sourceCanonicalPath, sourceSha256, sourceFileSizeBytes, sourceLastWriteTimeUtc);
    }

    internal static async Task<IReadOnlyList<DocumentTextBlock>?> LoadTextBlocksAsync(string dbPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(dbPath)) return null;
        try
        {
            await using var conn = OpenWorkspaceConnection(dbPath);
            await conn.OpenAsync(cancellationToken);
            await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);

            await using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='DocumentTextBlocks';";
                if (Convert.ToInt32(await checkCmd.ExecuteScalarAsync(cancellationToken)) == 0)
                    return null;
            }

            var list = new List<DocumentTextBlock>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT BlockIndex, PageNumber, Kind, HeadingLevel, Text, BboxX, BboxY, BboxW, BboxH, FontSize, IsBold, IsItalic
                FROM DocumentTextBlocks ORDER BY BlockIndex ASC;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var kind = reader.GetString(2).ToLowerInvariant() switch
                {
                    "heading" => TextBlockKind.Heading,
                    "listitem" => TextBlockKind.ListItem,
                    "caption" => TextBlockKind.Caption,
                    "headerfooter" => TextBlockKind.HeaderFooter,
                    _ => TextBlockKind.Paragraph
                };
                list.Add(new DocumentTextBlock(
                    reader.GetInt32(0),
                    reader.GetInt32(1),
                    kind,
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    reader.GetString(4),
                    new BoundingBox(reader.GetDouble(5), reader.GetDouble(6), reader.GetDouble(7), reader.GetDouble(8)),
                    reader.GetDouble(9),
                    reader.GetInt32(10) != 0,
                    reader.GetInt32(11) != 0));
            }
            return list.Count > 0 ? list : null;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static async Task SaveTextBlocksAsync(string dbPath, IReadOnlyList<DocumentTextBlock> blocks, CancellationToken cancellationToken)
    {
        if (!File.Exists(dbPath)) return;
        await using var conn = OpenWorkspaceConnection(dbPath);
        await conn.OpenAsync(cancellationToken);
        await SqliteModelSettingsRepository.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
        await EnsureWorkspaceSchemaAsync(conn, cancellationToken);

        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);
        await SqliteModelSettingsRepository.ExecuteNonQueryAsync(conn, tx, "DELETE FROM DocumentTextBlocks;", cancellationToken);

        foreach (var b in blocks)
        {
            string kindStr = b.Kind switch
            {
                TextBlockKind.Heading => "heading",
                TextBlockKind.ListItem => "listItem",
                TextBlockKind.Caption => "caption",
                TextBlockKind.HeaderFooter => "headerFooter",
                _ => "paragraph"
            };
            await SqliteModelSettingsRepository.ExecuteNonQueryAsync(
                conn, tx,
                """
                INSERT INTO DocumentTextBlocks (
                    BlockIndex, PageNumber, Kind, HeadingLevel, Text, BboxX, BboxY, BboxW, BboxH, FontSize, IsBold, IsItalic
                ) VALUES ($idx, $page, $kind, $lvl, $txt, $x, $y, $w, $h, $fs, $bold, $italic);
                """,
                cancellationToken,
                ("$idx", b.Index), ("$page", b.PageNumber), ("$kind", kindStr), ("$lvl", b.HeadingLevel),
                ("$txt", b.Text), ("$x", b.BoundingBoxPts.X), ("$y", b.BoundingBoxPts.Y),
                ("$w", b.BoundingBoxPts.Width), ("$h", b.BoundingBoxPts.Height), ("$fs", b.FontSize),
                ("$bold", b.IsBold ? 1 : 0), ("$italic", b.IsItalic ? 1 : 0));
        }

        await tx.CommitAsync(cancellationToken);
    }
}
