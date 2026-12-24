using System.Text.Json;
using Melomg.Application.Configuration;
using Melomg.Domain.Configuration;
using Melomg.Infrastructure.Kernel;

namespace Melomg.Infrastructure.Configuration;

public sealed class SqliteDefaultsRepository(SqliteSettingsDatabase settingsDb) : IDefaultSettingsRepository
{
    public async Task<MelomgDefaultsProfile> GetDefaultsAsync(CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);
        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT SettingsJson FROM DefaultSettings WHERE Id = 1 LIMIT 1;";
        var raw = await cmd.ExecuteScalarAsync(cancellationToken) as string;
        if (string.IsNullOrWhiteSpace(raw))
            return MelomgDefaultsProfile.CreateDefault();

        try
        {
            var dto = JsonSerializer.Deserialize(raw, DefaultsSettingsJsonContext.Default.MelomgDefaultsDto);
            if (dto is null)
                return MelomgDefaultsProfile.CreateDefault();

            return MelomgDefaultsProfile.Rehydrate(
                dto.Format, dto.Dpi, dto.Quality, dto.PaddingPx,
                dto.IncludeCaption, dto.IncludeMetadata, dto.EmitManifest, dto.TightBounds, dto.ExtractContour,
                dto.MaskStyle, dto.MaskColorHex, dto.MaskMode, dto.PreferPolygonMasks,
                dto.DefaultProvider, dto.AutoInstallRuntime, dto.OfflineByDefault,
                dto.TextFormat, dto.ExcludeHeadersFooters, dto.DeHyphenate, dto.NormalizeLigatures,
                dto.TightLabelMasks, dto.MaskPaddingPx, dto.EmitCoords, dto.TableFormat, dto.SplitPanels, dto.PreserveVectors);
        }
        catch
        {
            return MelomgDefaultsProfile.CreateDefault();
        }
    }

    public async Task SaveDefaultsAsync(MelomgDefaultsProfile profile, CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);
        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
        var dto = MelomgDefaultsDto.FromDomain(profile);
        string json = JsonSerializer.Serialize(dto, DefaultsSettingsJsonContext.Default.MelomgDefaultsDto);
        const string sql =
            """
            INSERT INTO DefaultSettings (Id, SettingsJson, UpdatedAtUtc)
            VALUES (1, $json, $ts)
            ON CONFLICT(Id) DO UPDATE SET SettingsJson = excluded.SettingsJson, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        await SqliteSettingsDatabase.ExecuteNonQueryAsync(conn, null, sql, cancellationToken,
            ("$json", json),
            ("$ts", TimeProvider.System.GetUtcNow().ToString("O")));
    }

    public async Task<MelomgDefaultsProfile> ResetDefaultsAsync(CancellationToken cancellationToken = default)
    {
        var defaults = MelomgDefaultsProfile.CreateDefault();
        await SaveDefaultsAsync(defaults, cancellationToken);
        return defaults;
    }
}
