using System.Text.Json.Serialization;
using Melomg.Domain.Documents;

namespace Melomg.Infrastructure.Documents;

[JsonSerializable(typeof(List<PdfPoint>))]
[JsonSerializable(typeof(IReadOnlyList<PdfPoint>))]
internal sealed partial class DocumentsJsonContext : JsonSerializerContext;
