using System.Text.Json.Serialization;
using Melomg.Application.Configuration;
using Melomg.Application.Documents;
using Melomg.Application.Models;

namespace Melomg.Infrastructure.Configuration;

internal sealed record ControlPanelApiError(bool Saved, string Error, string? Code = null);
internal sealed record ControlPanelModelSetRequest(string? ModelPath, double? ConfidenceThreshold, double? IouThreshold, string? Role);
internal sealed record ControlPanelModelThresholdRequest(double ConfidenceThreshold, double? IouThreshold, string? Role);
internal sealed record ControlPanelModelResetRequest(string? Role);
internal sealed record ControlPanelRuntimeInstallRequest(string? Provider, bool? IncludeModel, bool? Force);
internal sealed record ControlPanelRuntimeUninstallRequest(bool? KeepModel);
internal sealed record ControlPanelCacheClearRequest(bool? IncludeProjects);

[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ControlPanelStateResponse))]
[JsonSerializable(typeof(MelomgDefaultsDto))]
[JsonSerializable(typeof(UpdateDefaultsCommand))]
[JsonSerializable(typeof(ModelInfoResponse))]
[JsonSerializable(typeof(OnnxRuntimeStatus))]
[JsonSerializable(typeof(OnnxRuntimeUninstallResult))]
[JsonSerializable(typeof(CacheStatusDto))]
[JsonSerializable(typeof(CacheClearResultDto))]
[JsonSerializable(typeof(ControlPanelApiError))]
[JsonSerializable(typeof(ControlPanelModelSetRequest))]
[JsonSerializable(typeof(ControlPanelModelThresholdRequest))]
[JsonSerializable(typeof(ControlPanelModelResetRequest))]
[JsonSerializable(typeof(ControlPanelRuntimeInstallRequest))]
[JsonSerializable(typeof(ControlPanelRuntimeUninstallRequest))]
[JsonSerializable(typeof(ControlPanelCacheClearRequest))]
internal sealed partial class ControlPanelJsonContext : JsonSerializerContext;

[JsonSerializable(typeof(MelomgDefaultsDto))]
internal sealed partial class DefaultsSettingsJsonContext : JsonSerializerContext;
