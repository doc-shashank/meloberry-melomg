using System.Text.Json;
using Melomg.Application.Models;
using Melomg.Domain.Models;
using Melomg.Infrastructure.Kernel;

namespace Melomg.Infrastructure.Models;

public sealed class SqliteModelSettingsRepository(
    SqliteSettingsDatabase settingsDb,
    IOnnxModelInspector modelInspector) : IModelSettingsRepository
{
    public async Task<OnnxModelProfile> GetActiveModelProfileAsync(CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);

        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT ModelName, ModelPath, IsBuiltIn, ConfidenceThreshold, IouThreshold,
                   InputWidth, InputHeight, OpsetVersion, IrVersion, SupportedClassesJson
            FROM ModelSlots WHERE Role = 'layout' LIMIT 1;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return await modelInspector.GetBuiltInDefaultProfileAsync(cancellationToken);

        bool isBuiltIn = reader.GetInt32(2) != 0;
        string modelName = reader.GetString(0);
        string modelPath = isBuiltIn ? string.Empty : reader.GetString(1);
        var classes = reader.IsDBNull(9)
            ? ["figure", "diagram", "chart"]
            : JsonSerializer.Deserialize(reader.GetString(9), KernelJsonContext.Default.ListString)
                ?? ["figure", "diagram", "chart"];

        return OnnxModelProfile.Rehydrate(
            modelName, modelPath, isBuiltIn, reader.GetDouble(3), reader.GetDouble(4),
            reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7), reader.GetInt64(8), classes);
    }

    public async Task SaveModelProfileAsync(OnnxModelProfile profile, CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);

        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);

        const string sql =
            """
            INSERT INTO ModelSlots (
                Role, ModelName, ModelPath, EncoderPath, Enabled, IsBuiltIn, ConfidenceThreshold, IouThreshold,
                InputWidth, InputHeight, OpsetVersion, IrVersion, SupportedClassesJson, UpdatedAtUtc
            )
            VALUES ('layout', $name, $path, NULL, 1, $builtIn, $conf, $iou, $w, $h, $opset, $ir, $classes, $ts)
            ON CONFLICT(Role) DO UPDATE SET
                ModelName = excluded.ModelName, ModelPath = excluded.ModelPath, IsBuiltIn = excluded.IsBuiltIn,
                ConfidenceThreshold = excluded.ConfidenceThreshold, IouThreshold = excluded.IouThreshold,
                InputWidth = excluded.InputWidth, InputHeight = excluded.InputHeight,
                OpsetVersion = excluded.OpsetVersion, IrVersion = excluded.IrVersion,
                SupportedClassesJson = excluded.SupportedClassesJson, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;

        await SqliteSettingsDatabase.ExecuteNonQueryAsync(conn, null, sql, cancellationToken,
            ("$name", profile.ModelName),
            ("$path", profile.ModelPath),
            ("$builtIn", profile.IsBuiltIn ? 1 : 0),
            ("$conf", profile.ConfidenceThreshold),
            ("$iou", profile.IouThreshold),
            ("$w", profile.InputWidth),
            ("$h", profile.InputHeight),
            ("$opset", profile.OpsetVersion),
            ("$ir", profile.IrVersion),
            ("$classes", JsonSerializer.Serialize(profile.SupportedClasses, KernelJsonContext.Default.IReadOnlyListString)),
            ("$ts", TimeProvider.System.GetUtcNow().ToString("O")));
    }

    public async Task<OnnxModelProfile> ResetModelProfileAsync(CancellationToken cancellationToken = default)
    {
        var defaults = await modelInspector.GetBuiltInDefaultProfileAsync(cancellationToken);
        await SaveModelProfileAsync(defaults, cancellationToken);
        return defaults;
    }

    public async Task<IReadOnlyList<ModelSlotProfile>> GetModelSlotsAsync(CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);
        var slots = new List<ModelSlotProfile>();
        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT Role, ModelName, ModelPath, EncoderPath, Enabled, ConfidenceThreshold, IouThreshold, InputWidth, InputHeight
            FROM ModelSlots WHERE Role <> 'layout' ORDER BY Role ASC;
            """;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!ModelRoleHelper.TryParse(reader.GetString(0), out var role))
                continue;
            slots.Add(new ModelSlotProfile(
                role,
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(4) != 0,
                reader.GetDouble(5),
                reader.GetDouble(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }
        return slots;
    }

    public async Task<ModelSlotProfile?> GetModelSlotAsync(ModelRole role, CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);
        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT Role, ModelName, ModelPath, EncoderPath, Enabled, ConfidenceThreshold, IouThreshold, InputWidth, InputHeight
            FROM ModelSlots WHERE Role = $role LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$role", ModelRoleHelper.Format(role));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;
        return new ModelSlotProfile(
            role,
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(4) != 0,
            reader.GetDouble(5),
            reader.GetDouble(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.IsDBNull(3) ? null : reader.GetString(3));
    }

    public async Task SaveModelSlotAsync(ModelSlotProfile slot, CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);
        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
        const string sql =
            """
            INSERT INTO ModelSlots (
                Role, ModelName, ModelPath, EncoderPath, Enabled, ConfidenceThreshold, IouThreshold, InputWidth, InputHeight, UpdatedAtUtc
            ) VALUES ($role, $name, $path, $enc, $enabled, $conf, $iou, $w, $h, $ts)
            ON CONFLICT(Role) DO UPDATE SET
                ModelName = excluded.ModelName, ModelPath = excluded.ModelPath, EncoderPath = excluded.EncoderPath,
                Enabled = excluded.Enabled, ConfidenceThreshold = excluded.ConfidenceThreshold,
                IouThreshold = excluded.IouThreshold, InputWidth = excluded.InputWidth,
                InputHeight = excluded.InputHeight, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        await SqliteSettingsDatabase.ExecuteNonQueryAsync(conn, null, sql, cancellationToken,
            ("$role", ModelRoleHelper.Format(slot.Role)),
            ("$name", slot.ModelName),
            ("$path", slot.ModelPath),
            ("$enc", slot.EncoderPath),
            ("$enabled", slot.Enabled ? 1 : 0),
            ("$conf", slot.ConfidenceThreshold),
            ("$iou", slot.IouThreshold),
            ("$w", slot.InputWidth),
            ("$h", slot.InputHeight),
            ("$ts", TimeProvider.System.GetUtcNow().ToString("O")));
    }

    public async Task DeleteModelSlotAsync(ModelRole role, CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);
        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await SqliteSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
        await SqliteSettingsDatabase.ExecuteNonQueryAsync(conn, null, "DELETE FROM ModelSlots WHERE Role = $role;", cancellationToken,
            ("$role", ModelRoleHelper.Format(role)));
    }
}
