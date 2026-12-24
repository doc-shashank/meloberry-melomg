using System.Text.Json.Serialization;

namespace Melomg.Infrastructure.Kernel;

[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
internal sealed partial class KernelJsonContext : JsonSerializerContext;
