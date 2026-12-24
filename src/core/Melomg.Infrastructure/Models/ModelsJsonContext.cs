using System.Text.Json.Serialization;

namespace Melomg.Infrastructure.Models;

internal sealed record OnnxRuntimeManifestFile(string FileName, long SizeBytes, string Sha256);

internal sealed record OnnxRuntimeManifest(string Version, string Provider, DateTimeOffset InstalledAtUtc, IReadOnlyList<OnnxRuntimeManifestFile> Files);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OnnxRuntimeManifest))]
internal sealed partial class RuntimeManifestJsonContext : JsonSerializerContext;
