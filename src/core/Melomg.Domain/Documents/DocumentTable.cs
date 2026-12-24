using System.Text;

namespace Melomg.Domain.Documents;

/// <summary>
/// Represents a structured table reconstructed from PDF vector rules and/or text-column geometry.
/// </summary>
public sealed record ExtractedTable(
    string? FigureId,
    int PageNumber,
    BoundingBox BoundingBoxPts,
    string? Caption,
    string? TableNumber,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    bool HasHeaderRow = true)
{
    public int RowCount => Rows.Count;
    public int ColumnCount => Rows.Count == 0 ? 0 : Rows.Max(r => r.Count);

    public string ToMarkdown(bool includeCaption = true)
    {
        int cols = ColumnCount;
        if (Rows.Count == 0 || cols == 0)
            return string.IsNullOrWhiteSpace(Caption) ? string.Empty : $"> *{Caption.Trim()}*";

        var sb = new StringBuilder();
        if (includeCaption && !string.IsNullOrWhiteSpace(Caption))
        {
            sb.Append("> *").Append(Caption.Trim()).AppendLine("*");
            sb.AppendLine();
        }

        IReadOnlyList<string> headerRow = HasHeaderRow
            ? Rows[0]
            : Enumerable.Range(1, cols).Select(i => $"Column {i}").ToArray();

        AppendPipeRow(sb, headerRow, cols);

        sb.Append('|');
        for (int c = 0; c < cols; c++)
            sb.Append(" --- |");
        sb.AppendLine();

        int dataStart = HasHeaderRow ? 1 : 0;
        for (int r = dataStart; r < Rows.Count; r++)
            AppendPipeRow(sb, Rows[r], cols);

        return sb.ToString().TrimEnd();
    }

    private static void AppendPipeRow(StringBuilder sb, IReadOnlyList<string> cells, int colCount)
    {
        sb.Append('|');
        for (int c = 0; c < colCount; c++)
        {
            string raw = c < cells.Count ? (cells[c] ?? string.Empty) : string.Empty;
            string escaped = EscapeCell(raw);
            sb.Append(' ').Append(escaped).Append(" |");
        }
        sb.AppendLine();
    }

    private static string EscapeCell(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        return text
            .Trim()
            .Replace("\r\n", "<br>", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal);
    }
}
