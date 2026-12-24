using System.Text;

namespace Melomg.Domain.Documents;

public enum SectionSplitMode { None, Heading, Page }

/// <summary>
/// A partitioned document section (either a higher-level singular Markdown file
/// or a flat folder for lower-level headings / individual pages).
/// </summary>
public sealed record DocumentSection(
    int Index,
    int Level,
    string Title,
    string Slug,
    bool IsFolder,
    IReadOnlyList<string> ParentHeadings,
    int StartPage,
    int EndPage,
    double StartY,
    double EndY,
    IReadOnlyList<DocumentTextBlock> Blocks)
{
    public string RenderMarkdown(
        IReadOnlyList<(DocumentFigure Figure, string RelativeImagePath, string? InlineTableMarkdown)>? assignedAssets = null)
    {
        var sb = new StringBuilder();

        if (ParentHeadings.Count > 0)
        {
            sb.Append("> **Part of:** ");
            sb.AppendLine(string.Join(" > ", ParentHeadings));
            sb.AppendLine();
        }

        var orderedAssets = assignedAssets is { Count: > 0 }
            ? assignedAssets
                .OrderBy(a => a.Figure.PageNumber)
                .ThenBy(a => a.Figure.BoundingBox.Y)
                .ThenBy(a => a.Figure.Index)
                .ToList()
            : [];

        int nextAssetIdx = 0;

        foreach (var block in Blocks)
        {
            while (nextAssetIdx < orderedAssets.Count &&
                   IsBeforeBlock(orderedAssets[nextAssetIdx].Figure, block))
            {
                AppendAssetMarkdown(sb, orderedAssets[nextAssetIdx]);
                nextAssetIdx++;
            }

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

        while (nextAssetIdx < orderedAssets.Count)
        {
            AppendAssetMarkdown(sb, orderedAssets[nextAssetIdx]);
            nextAssetIdx++;
        }

        return sb.ToString().TrimEnd();
    }

    private static bool IsBeforeBlock(DocumentFigure fig, DocumentTextBlock block)
    {
        if (fig.PageNumber != block.PageNumber)
            return fig.PageNumber < block.PageNumber;
        return fig.BoundingBox.Y < block.BoundingBoxPts.Y;
    }

    private static void AppendAssetMarkdown(
        StringBuilder sb,
        (DocumentFigure Figure, string RelativeImagePath, string? InlineTableMarkdown) asset)
    {
        var (fig, relImg, tableMd) = asset;
        string alt = !string.IsNullOrWhiteSpace(fig.Caption)
            ? fig.Caption!.Trim()
            : (!string.IsNullOrWhiteSpace(fig.Label) ? fig.Label.Trim() : $"{fig.Category} {fig.Index}");
        alt = alt.Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(relImg))
        {
            sb.Append("![").Append(alt).Append("](").Append(relImg.Replace('\\', '/')).AppendLine(")");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(tableMd))
        {
            sb.AppendLine(tableMd.Trim());
            sb.AppendLine();
        }
    }
}

/// <summary>
/// Pure-domain router that partitions structured text blocks into heading-wise or page-wise sections,
/// filters by heading query/level, and maps extracted figures/tables to their owning section.
/// </summary>
public static class DocumentSectionPartitioner
{
    public static IReadOnlyList<DocumentTextBlock> FilterByHeading(
        IReadOnlyList<DocumentTextBlock> blocks,
        string? headingQuery = null,
        int? headingLevel = null)
    {
        if (string.IsNullOrWhiteSpace(headingQuery) && !headingLevel.HasValue)
            return blocks;

        string? needle = string.IsNullOrWhiteSpace(headingQuery) ? null : headingQuery.Trim();
        var filtered = new List<DocumentTextBlock>();

        bool capturing = false;
        int captureLevel = int.MaxValue;

        foreach (var b in blocks)
        {
            if (b.Kind == TextBlockKind.Heading)
            {
                int lvl = Math.Clamp(b.HeadingLevel ?? 2, 1, 4);
                bool matchesLevel = !headingLevel.HasValue || lvl == headingLevel.Value;
                bool matchesQuery = needle is null || b.Text.Contains(needle, StringComparison.OrdinalIgnoreCase);

                if (matchesLevel && matchesQuery)
                {
                    capturing = true;
                    captureLevel = lvl;
                    filtered.Add(b);
                    continue;
                }

                if (capturing)
                {
                    if (lvl <= captureLevel)
                    {
                        capturing = false;
                    }
                    else
                    {
                        filtered.Add(b);
                    }
                }
            }
            else if (capturing)
            {
                filtered.Add(b);
            }
        }

        return filtered;
    }

    /// <summary>
    /// Partitions blocks into sections.
    /// Higher-level heading splits (splitLevel &lt; folderThreshold, default level 1) emit singular files (IsFolder=false).
    /// Lower-level heading splits (splitLevel &gt;= folderThreshold, default level 2..4) emit flat separate folders (IsFolder=true)
    /// carrying parent heading breadcrumbs at the top of each content file.
    /// Page splits always emit flat per-page folders (page_001/, page_002/, ...).
    /// </summary>
    public static IReadOnlyList<DocumentSection> Partition(
        IReadOnlyList<DocumentTextBlock> blocks,
        SectionSplitMode splitMode,
        int splitLevel = 2,
        int folderThreshold = 2,
        string? headingQuery = null,
        int totalPages = 0)
    {
        int clampedSplitLevel = Math.Clamp(splitLevel, 1, 4);
        int clampedFolderThreshold = Math.Clamp(folderThreshold, 1, 4);

        if (splitMode == SectionSplitMode.Page)
            return PartitionByPage(blocks, totalPages);

        if (splitMode == SectionSplitMode.None)
        {
            var targetBlocks = FilterByHeading(blocks, headingQuery, headingLevel: null);
            if (targetBlocks.Count == 0)
                return [];
            return
            [
                new DocumentSection(
                    Index: 1,
                    Level: 0,
                    Title: "Document",
                    Slug: "document",
                    IsFolder: false,
                    ParentHeadings: [],
                    StartPage: targetBlocks.Min(b => b.PageNumber),
                    EndPage: targetBlocks.Max(b => b.PageNumber),
                    StartY: targetBlocks[0].BoundingBoxPts.Y,
                    EndY: targetBlocks[^1].BoundingBoxPts.Bottom,
                    Blocks: targetBlocks)
            ];
        }

        return PartitionByHeading(blocks, clampedSplitLevel, clampedFolderThreshold, headingQuery);
    }

    private static IReadOnlyList<DocumentSection> PartitionByPage(
        IReadOnlyList<DocumentTextBlock> blocks,
        int totalPages)
    {
        var byPage = blocks.GroupBy(b => b.PageNumber).ToDictionary(g => g.Key, g => g.ToList());
        var activeStack = new string?[5]; // 1..4
        var sections = new List<DocumentSection>();

        int maxPage = Math.Max(totalPages, blocks.Count > 0 ? blocks.Max(b => b.PageNumber) : 0);
        var pageNumbers = byPage.Count > 0
            ? byPage.Keys.OrderBy(p => p).ToList()
            : (maxPage > 0 ? Enumerable.Range(1, maxPage).ToList() : []);

        int idx = 1;
        foreach (int page in pageNumbers)
        {
            var pageBlocks = byPage.TryGetValue(page, out var list) ? list : [];
            var entryParents = SnapshotActiveParents(activeStack, maxLevelExclusive: 5);

            foreach (var b in pageBlocks)
            {
                if (b.Kind == TextBlockKind.Heading)
                {
                    int lvl = Math.Clamp(b.HeadingLevel ?? 2, 1, 4);
                    activeStack[lvl] = FormatHeadingBreadcrumb(lvl, b.Text);
                    for (int deeper = lvl + 1; deeper <= 4; deeper++)
                        activeStack[deeper] = null;
                }
            }

            sections.Add(new DocumentSection(
                Index: idx++,
                Level: 0,
                Title: $"Page {page}",
                Slug: $"page_{page:D3}",
                IsFolder: true,
                ParentHeadings: entryParents,
                StartPage: page,
                EndPage: page,
                StartY: pageBlocks.Count > 0 ? pageBlocks[0].BoundingBoxPts.Y : 0,
                EndY: pageBlocks.Count > 0 ? pageBlocks[^1].BoundingBoxPts.Bottom : 10000,
                Blocks: pageBlocks));
        }

        return sections;
    }

    private static IReadOnlyList<DocumentSection> PartitionByHeading(
        IReadOnlyList<DocumentTextBlock> blocks,
        int splitLevel,
        int folderThreshold,
        string? headingQuery)
    {
        if (blocks.Count == 0)
            return [];

        bool useFlatFolders = splitLevel >= folderThreshold;
        var activeStack = new string?[5]; // 1..4

        var rawSections = new List<(int Level, string Title, IReadOnlyList<string> Parents, List<DocumentTextBlock> Blocks)>();
        var currentBlocks = new List<DocumentTextBlock>();
        string currentTitle = "Overview";
        int currentLevel = 0;
        IReadOnlyList<string> currentParents = [];

        void FlushCurrent()
        {
            if (currentBlocks.Count == 0)
                return;
            if (useFlatFolders &&
                currentLevel > 0 &&
                currentLevel < splitLevel &&
                currentBlocks.All(b => b.Kind == TextBlockKind.Heading))
            {
                currentBlocks.Clear();
                return;
            }
            rawSections.Add((currentLevel, currentTitle, currentParents, [.. currentBlocks]));
            currentBlocks.Clear();
        }

        foreach (var block in blocks)
        {
            if (block.Kind == TextBlockKind.Heading)
            {
                int lvl = Math.Clamp(block.HeadingLevel ?? 2, 1, 4);

                if (lvl <= splitLevel)
                {
                    // Update heading hierarchy BEFORE deciding section ownership
                    var parentsBefore = SnapshotActiveParents(activeStack, maxLevelExclusive: lvl);
                    activeStack[lvl] = FormatHeadingBreadcrumb(lvl, block.Text);
                    for (int deeper = lvl + 1; deeper <= 4; deeper++)
                        activeStack[deeper] = null;

                    if (lvl == splitLevel || !useFlatFolders)
                    {
                        FlushCurrent();
                        currentLevel = lvl;
                        currentTitle = block.Text.Trim();
                        currentParents = parentsBefore;
                        currentBlocks.Add(block);
                    }
                    else
                    {
                        // Higher heading encountered while splitting at a lower folder level:
                        // Flush previous lower section and start an overview/intro bucket under this higher heading
                        // unless the very next block is already a splitLevel heading (handled naturally on flush).
                        FlushCurrent();
                        currentLevel = lvl;
                        currentTitle = block.Text.Trim();
                        currentParents = parentsBefore;
                        currentBlocks.Add(block);
                    }
                    continue;
                }
                else
                {
                    // Deeper subheading inside current section
                    activeStack[lvl] = FormatHeadingBreadcrumb(lvl, block.Text);
                    for (int deeper = lvl + 1; deeper <= 4; deeper++)
                        activeStack[deeper] = null;
                    currentBlocks.Add(block);
                    continue;
                }
            }

            currentBlocks.Add(block);
        }

        FlushCurrent();

        // Filter by optional heading query (matching either section title or any parent heading)
        if (!string.IsNullOrWhiteSpace(headingQuery))
        {
            string needle = headingQuery.Trim();
            rawSections = rawSections
                .Where(s =>
                    s.Title.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    s.Parents.Any(p => p.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        var usedSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<DocumentSection>(rawSections.Count);
        int seq = 1;
        foreach (var sec in rawSections)
        {
            bool isFolder = sec.Level >= folderThreshold || (useFlatFolders && sec.Level > 0 && sec.Level >= splitLevel);
            // If this is a higher-level heading (level < folderThreshold), keep it as a singular file even if splitting deeper
            if (sec.Level > 0 && sec.Level < folderThreshold)
                isFolder = false;

            string baseSlug = $"{seq:D2}_{SanitizeSlug(sec.Title)}";
            string uniqueSlug = baseSlug;
            int suffix = 2;
            while (!usedSlugs.Add(uniqueSlug))
                uniqueSlug = $"{baseSlug}_{suffix++}";

            int startPage = sec.Blocks.Min(b => b.PageNumber);
            int endPage = sec.Blocks.Max(b => b.PageNumber);
            double startY = sec.Blocks[0].BoundingBoxPts.Y;
            double endY = sec.Blocks[^1].BoundingBoxPts.Bottom;

            result.Add(new DocumentSection(
                Index: seq++,
                Level: sec.Level,
                Title: sec.Title,
                Slug: uniqueSlug,
                IsFolder: isFolder,
                ParentHeadings: sec.Parents,
                StartPage: startPage,
                EndPage: endPage,
                StartY: startY,
                EndY: endY,
                Blocks: sec.Blocks));
        }

        return result;
    }

    public static Dictionary<int, List<DocumentFigure>> AssignFiguresToSections(
        IReadOnlyList<DocumentSection> sections,
        IReadOnlyList<DocumentFigure> figures)
    {
        var map = new Dictionary<int, List<DocumentFigure>>();
        foreach (var s in sections)
            map[s.Index] = [];

        if (sections.Count == 0 || figures.Count == 0)
            return map;

        foreach (var fig in figures)
        {
            DocumentSection? best = null;

            // 1. Exact page + vertical position match (last section that started on or before this figure's position)
            for (int i = 0; i < sections.Count; i++)
            {
                var sec = sections[i];
                bool startedBefore =
                    sec.StartPage < fig.PageNumber ||
                    (sec.StartPage == fig.PageNumber && sec.StartY <= fig.BoundingBox.Y + 18.0);
                bool endsAfter =
                    sec.EndPage > fig.PageNumber ||
                    (sec.EndPage == fig.PageNumber && sec.EndY >= fig.BoundingBox.Y - 36.0);

                if (startedBefore && endsAfter)
                    best = sec;
            }

            // 2. Fallback: last section starting on or before figure's page
            if (best is null)
            {
                for (int i = sections.Count - 1; i >= 0; i--)
                {
                    if (sections[i].StartPage <= fig.PageNumber)
                    {
                        best = sections[i];
                        break;
                    }
                }
            }

            best ??= sections[0];
            map[best.Index].Add(fig);
        }

        return map;
    }

    private static IReadOnlyList<string> SnapshotActiveParents(string?[] stack, int maxLevelExclusive)
    {
        var list = new List<string>();
        int limit = Math.Min(maxLevelExclusive, stack.Length);
        for (int i = 1; i < limit; i++)
        {
            if (!string.IsNullOrWhiteSpace(stack[i]))
                list.Add(stack[i]!);
        }
        return list;
    }

    private static string FormatHeadingBreadcrumb(int level, string text) =>
        $"{new string('#', Math.Clamp(level, 1, 4))} {text.Trim()}";

    public static string SanitizeSlug(string? raw, int maxLen = 48)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "section";

        var sb = new StringBuilder(Math.Min(raw.Length, maxLen));
        bool lastUnderscore = false;
        foreach (char c in raw.Trim())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                lastUnderscore = false;
            }
            else if (!lastUnderscore && sb.Length > 0)
            {
                sb.Append('_');
                lastUnderscore = true;
            }

            if (sb.Length >= maxLen)
                break;
        }

        string cleaned = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "section" : cleaned;
    }
}
