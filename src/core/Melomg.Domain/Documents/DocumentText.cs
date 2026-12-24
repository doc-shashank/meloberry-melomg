using System.Globalization;
using System.Text;
using Melomg.Domain.Kernel;

namespace Melomg.Domain.Documents;

public enum TextBlockKind
{
    Heading,
    Paragraph,
    ListItem,
    Caption,
    HeaderFooter,
    Table
}

public sealed record DocumentTextBlock(
    int Index,
    int PageNumber,
    TextBlockKind Kind,
    int? HeadingLevel,
    string Text,
    BoundingBox BoundingBoxPts,
    double FontSize,
    bool IsBold = false,
    bool IsItalic = false);

public sealed record DocumentTextExtractionOptions(
    IReadOnlyList<int>? Pages,
    string Format,
    bool IncludeCaptions,
    bool ExcludeHeadersFooters,
    bool DeHyphenate,
    bool NormalizeLigatures,
    string? HeadingQuery = null,
    int? HeadingLevel = null,
    bool IncludeTables = true)
{
    public static Result<DocumentTextExtractionOptions> Create(
        string? pagesSpec = null,
        string? format = "markdown",
        bool includeCaptions = false,
        bool excludeHeadersFooters = true,
        bool deHyphenate = true,
        bool normalizeLigatures = true,
        string? headingQuery = null,
        int? headingLevel = null,
        bool includeTables = true)
    {
        string normalizedFormat = string.IsNullOrWhiteSpace(format) ? "markdown" : format.Trim().ToLowerInvariant();
        if (normalizedFormat is not ("markdown" or "json"))
            return new Error("Text.InvalidFormat", $"Text output format '{format}' must be 'markdown' or 'json'.", ErrorType.Validation);

        if (headingLevel.HasValue && headingLevel.Value is < 1 or > 4)
            return new Error("Text.InvalidHeadingLevel", $"Heading level {headingLevel.Value} must be within [1..4].", ErrorType.Validation);

        IReadOnlyList<int>? parsedPages = null;
        if (!string.IsNullOrWhiteSpace(pagesSpec) &&
            !string.Equals(pagesSpec.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            var pagesRes = ParsePageSpec(pagesSpec);
            if (!pagesRes.IsSuccess) return pagesRes.Error!;
            parsedPages = pagesRes.Value;
        }

        return new DocumentTextExtractionOptions(
            parsedPages,
            normalizedFormat,
            includeCaptions,
            excludeHeadersFooters,
            deHyphenate,
            normalizeLigatures,
            string.IsNullOrWhiteSpace(headingQuery) ? null : headingQuery.Trim(),
            headingLevel,
            includeTables);
    }

    public static Result<IReadOnlyList<int>> ParsePageSpec(string raw)
    {
        var pages = new SortedSet<int>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int dash = part.IndexOf('-');
            if (dash > 0 && dash < part.Length - 1)
            {
                if (!int.TryParse(part[..dash], NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) ||
                    !int.TryParse(part[(dash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int end) ||
                    start < 1 || end < start || end - start > 5000)
                {
                    return new Error("Text.InvalidPageRange", $"Invalid page range '{part}'. Expected positive integers like '1-5'.", ErrorType.Validation);
                }
                for (int p = start; p <= end; p++)
                    pages.Add(p);
            }
            else
            {
                if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int single) || single < 1)
                    return new Error("Text.InvalidPageRange", $"Invalid page number '{part}'. Expected positive 1-based page number.", ErrorType.Validation);
                pages.Add(single);
            }
        }

        if (pages.Count == 0)
            return new Error("Text.InvalidPageRange", "Page selector cannot be empty.", ErrorType.Validation);

        return Result<IReadOnlyList<int>>.Success(pages.ToList());
    }
}

public sealed record ExtractedTextDocument(
    string? DocumentId,
    string SourcePdfPath,
    int PageCount,
    IReadOnlyList<DocumentTextBlock> Blocks,
    bool FromCache = false)
{
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        foreach (var block in Blocks)
        {
            if (string.IsNullOrWhiteSpace(block.Text))
                continue;

            switch (block.Kind)
            {
                case TextBlockKind.Heading:
                    int level = Math.Clamp(block.HeadingLevel ?? 2, 1, 6);
                    sb.Append('#', level).Append(' ').AppendLine(block.Text.Trim());
                    sb.AppendLine();
                    break;
                case TextBlockKind.ListItem:
                    string item = block.Text.Trim();
                    if (!item.StartsWith("- ", StringComparison.Ordinal) &&
                        !item.StartsWith("* ", StringComparison.Ordinal) &&
                        !(item.Length >= 3 && char.IsDigit(item[0]) && (item[1] == '.' || item[1] == ')')))
                    {
                        sb.Append("- ").AppendLine(item);
                    }
                    else
                    {
                        sb.AppendLine(item);
                    }
                    break;
                case TextBlockKind.Caption:
                    sb.Append("> *").Append(block.Text.Trim()).AppendLine("*");
                    sb.AppendLine();
                    break;
                case TextBlockKind.Table:
                    sb.AppendLine(block.Text.Trim());
                    sb.AppendLine();
                    break;
                default:
                    sb.AppendLine(block.Text.Trim());
                    sb.AppendLine();
                    break;
            }
        }
        return sb.ToString().TrimEnd();
    }
}
