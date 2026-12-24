using System.Text;
using System.Text.RegularExpressions;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Infrastructure.PdfAnalysis;

/// <summary>
/// Extracts structured headings (H1-H4), paragraphs, list items, and captions in reading order
/// from parsed PDF page scenes, excluding figure-interior diagram labels and repeated running headers/footers.
/// </summary>
public sealed partial class PdfTextStructureExtractor(
    HybridOnnxPdfIngestionEngine pdfEngine) : IPdfTextExtractor
{
    public async Task<Result<ExtractedTextDocument>> ExtractTextAsync(
        string pdfPath,
        string? documentId,
        IReadOnlyList<DocumentFigure>? knownFigures,
        DocumentTextExtractionOptions options,
        CancellationToken cancellationToken = default)
    {
        var scenesRes = await pdfEngine.GetOrParsePageScenesAsync(pdfPath, options.Pages, cancellationToken);
        if (!scenesRes.IsSuccess) return scenesRes.Error!;

        var (totalPages, scenes) = scenesRes.Value;
        var figuresByPage = knownFigures is { Count: > 0 }
            ? knownFigures.GroupBy(f => f.PageNumber).ToDictionary(g => g.Key, g => g.ToList())
            : new Dictionary<int, List<DocumentFigure>>();

        var pageLineSets = new List<(ParsedPageScene Scene, List<ParsedTextSpan> Lines)>(scenes.Count);
        var headerFooterFreq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var bodyFontSamples = new List<double>();

        foreach (var scene in scenes)
        {
            var merged = PageFigureDetector.MergeTextSpansOnSameLine(scene.TextSpans, maxGapPts: 14.0);
            var lines = new List<ParsedTextSpan>(merged.Count);
            figuresByPage.TryGetValue(scene.PageInfo.PageNumber, out var pageFigs);

            foreach (var span in merged)
            {
                string trimmed = span.Text.Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;

                // Exclude diagram-interior labels inside known figure artwork bounds
                if (pageFigs is not null && IsInsideAnyFigureArtwork(span, pageFigs))
                    continue;

                lines.Add(span);

                bool inEdgeBand = span.Y <= 52.0 || span.Bottom >= scene.PageInfo.HeightPts - 46.0;
                if (inEdgeBand)
                {
                    string normKey = NormalizeHeaderKey(trimmed);
                    if (!string.IsNullOrEmpty(normKey))
                        headerFooterFreq[normKey] = headerFooterFreq.GetValueOrDefault(normKey) + 1;
                }
                else if (trimmed.Length >= 20)
                {
                    bodyFontSamples.Add(Math.Round(span.FontSize, 1));
                }
            }

            pageLineSets.Add((scene, lines));
        }

        double bodyMedianFont = ComputeMedian(bodyFontSamples, fallback: 10.5);
        var blocks = new List<DocumentTextBlock>();
        int blockIdx = 1;

        foreach (var (scene, lines) in pageLineSets)
        {
            if (lines.Count == 0) continue;

            double pageW = scene.PageInfo.WidthPts;
            double pageH = scene.PageInfo.HeightPts;
            var orderedLines = OrderLinesInReadingOrder(lines, pageW);

            var currentGroup = new List<ParsedTextSpan>();
            bool currentIsHeaderFooter = false;

            void FlushGroup()
            {
                if (currentGroup.Count == 0) return;

                string joined = JoinGroupLines(currentGroup, options.DeHyphenate, options.NormalizeLigatures);
                if (!string.IsNullOrWhiteSpace(joined))
                {
                    double minX = currentGroup.Min(s => s.X);
                    double minY = currentGroup.Min(s => s.Y);
                    double maxX = currentGroup.Max(s => s.Right);
                    double maxY = currentGroup.Max(s => s.Bottom);
                    var box = new BoundingBox(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)).ClampToPage(pageW, pageH);
                    double avgFont = Math.Round(currentGroup.Average(s => s.FontSize), 2);
                    bool isBold = currentGroup.Count(s => s.IsBold) * 2 >= currentGroup.Count;
                    bool isItalic = currentGroup.Count(s => s.IsItalic) * 2 >= currentGroup.Count;

                    var (kind, headingLevel) = ClassifyBlock(joined, currentGroup.Count, avgFont, isBold, bodyMedianFont, currentIsHeaderFooter);
                    if (kind == TextBlockKind.HeaderFooter && options.ExcludeHeadersFooters)
                    {
                        currentGroup.Clear();
                        return;
                    }
                    if (kind == TextBlockKind.Caption && !options.IncludeCaptions)
                    {
                        currentGroup.Clear();
                        return;
                    }

                    blocks.Add(new DocumentTextBlock(
                        blockIdx++,
                        scene.PageInfo.PageNumber,
                        kind,
                        headingLevel,
                        joined,
                        box,
                        avgFont,
                        isBold,
                        isItalic));
                }

                currentGroup.Clear();
            }

            foreach (var line in orderedLines)
            {
                bool isEdgeHf = IsHeaderOrFooterLine(line, pageH, headerFooterFreq, pageLineSets.Count);
                if (currentGroup.Count == 0)
                {
                    currentGroup.Add(line);
                    currentIsHeaderFooter = isEdgeHf;
                    continue;
                }

                var prev = currentGroup[^1];
                if (ShouldStartNewBlock(prev, line, currentIsHeaderFooter, isEdgeHf, pageW, bodyMedianFont))
                {
                    FlushGroup();
                    currentGroup.Add(line);
                    currentIsHeaderFooter = isEdgeHf;
                }
                else
                {
                    currentGroup.Add(line);
                }
            }

            FlushGroup();

            // Reconstruct known Table figures on this page as structured Markdown Table blocks in reading order
            if (options.IncludeTables &&
                figuresByPage.TryGetValue(scene.PageInfo.PageNumber, out var pageTables))
            {
                var tableFigs = pageTables
                    .Where(f => f.Category == FigureCategory.Table)
                    .OrderBy(f => f.BoundingBox.Y)
                    .ThenBy(f => f.BoundingBox.X)
                    .ToList();

                foreach (var tf in tableFigs)
                {
                    var table = PdfTableStructureExtractor.ReconstructFromScene(scene, tf.BoundingBox, tf.Id, tf.Caption, tf.FigureNumber);
                    string md = table.ToMarkdown(includeCaption: options.IncludeCaptions);
                    if (!string.IsNullOrWhiteSpace(md))
                    {
                        blocks.Add(new DocumentTextBlock(
                            blockIdx++,
                            scene.PageInfo.PageNumber,
                            TextBlockKind.Table,
                            null,
                            md,
                            tf.BoundingBox,
                            bodyMedianFont,
                            IsBold: false,
                            IsItalic: false));
                    }
                }
            }
        }

        // Keep blocks ordered by page, then vertical position on page so inline reconstructed tables land in reading order
        var orderedBlocks = blocks
            .OrderBy(b => b.PageNumber)
            .ThenBy(b => b.BoundingBoxPts.Y)
            .ThenBy(b => b.Index)
            .Select((b, idx) => b with { Index = idx + 1 })
            .ToList();

        return new ExtractedTextDocument(documentId, pdfPath, totalPages, orderedBlocks, FromCache: false);
    }

    private static bool IsInsideAnyFigureArtwork(ParsedTextSpan span, List<DocumentFigure> pageFigs)
    {
        double cx = span.X + span.Width * 0.5;
        double cy = span.Y + span.EffectiveHeight * 0.5;
        foreach (var fig in pageFigs)
        {
            if (fig.CaptionBoundingBox is { } cap &&
                cx >= cap.X - 2 && cx <= cap.Right + 2 &&
                cy >= cap.Y - 2 && cy <= cap.Bottom + 2)
            {
                return false;
            }

            var b = fig.BoundingBox;
            if (cx >= b.X + 2 && cx <= b.Right - 2 && cy >= b.Y + 2 && cy <= b.Bottom - 2)
                return true;
        }
        return false;
    }

    private static bool IsHeaderOrFooterLine(
        ParsedTextSpan line,
        double pageH,
        Dictionary<string, int> edgeFreq,
        int totalParsedPages)
    {
        bool inEdge = line.Y <= 52.0 || line.Bottom >= pageH - 46.0;
        if (!inEdge) return false;

        string trimmed = line.Text.Trim();
        if (BarePageNumberRegex().IsMatch(trimmed))
            return true;

        string key = NormalizeHeaderKey(trimmed);
        return totalParsedPages >= 2 && !string.IsNullOrEmpty(key) && edgeFreq.GetValueOrDefault(key) >= 2;
    }

    private static List<ParsedTextSpan> OrderLinesInReadingOrder(List<ParsedTextSpan> lines, double pageW)
    {
        double midX = pageW * 0.50;
        var leftOnly = lines.Where(l => l.Right < pageW * 0.53).ToList();
        var rightOnly = lines.Where(l => l.X > pageW * 0.47).ToList();

        bool isTwoColumn = leftOnly.Count >= 3 && rightOnly.Count >= 3;
        if (!isTwoColumn)
            return lines.OrderBy(l => Math.Round(l.Y / 2.0)).ThenBy(l => l.X).ToList();

        var spanning = lines
            .Where(l => !(l.Right < pageW * 0.53) && !(l.X > pageW * 0.47))
            .OrderBy(l => l.Y)
            .ThenBy(l => l.X)
            .ToList();

        int bands = spanning.Count + 1;
        var leftBands = Enumerable.Range(0, bands).Select(_ => new List<ParsedTextSpan>()).ToArray();
        var rightBands = Enumerable.Range(0, bands).Select(_ => new List<ParsedTextSpan>()).ToArray();

        foreach (var l in lines)
        {
            if (!(l.Right < pageW * 0.53) && !(l.X > pageW * 0.47))
                continue;

            double cy = l.Y + l.EffectiveHeight * 0.5;
            int band = 0;
            while (band < spanning.Count && cy >= spanning[band].Y + spanning[band].EffectiveHeight * 0.5)
                band++;

            if (l.X + l.Width * 0.5 < midX)
                leftBands[band].Add(l);
            else
                rightBands[band].Add(l);
        }

        var ordered = new List<ParsedTextSpan>(lines.Count);
        for (int b = 0; b < bands; b++)
        {
            ordered.AddRange(leftBands[b].OrderBy(l => l.Y).ThenBy(l => l.X));
            ordered.AddRange(rightBands[b].OrderBy(l => l.Y).ThenBy(l => l.X));
            if (b < spanning.Count)
                ordered.Add(spanning[b]);
        }
        return ordered;
    }

    private static bool ShouldStartNewBlock(
        ParsedTextSpan prev,
        ParsedTextSpan curr,
        bool prevHf,
        bool currHf,
        double pageW,
        double bodyMedianFont)
    {
        if (prevHf != currHf) return true;

        // Column jump (vertical jump upward or large horizontal shift across gutter)
        if (curr.Y < prev.Y - 4.0) return true;
        if (prev.Right < pageW * 0.52 && curr.X > pageW * 0.48) return true;

        double vGap = curr.Y - prev.Bottom;
        double lineH = Math.Max(prev.EffectiveHeight, curr.EffectiveHeight);
        if (vGap > Math.Max(lineH * 0.65, 8.5)) return true;

        if (Math.Abs(curr.FontSize - prev.FontSize) >= 1.2) return true;
        if (prev.IsBold != curr.IsBold && (prev.FontSize >= bodyMedianFont * 1.05 || curr.FontSize >= bodyMedianFont * 1.05))
            return true;

        string currText = curr.Text.TrimStart();
        if (ListItemPrefixRegex().IsMatch(currText)) return true;
        if (FigureNumberNormalizer.TryParseFigureCaption(currText, out _))
            return true;

        // Paragraph first-line indent detection
        if (curr.X - prev.X >= Math.Max(12.0, curr.FontSize * 1.1) &&
            prev.Text.TrimEnd() is { Length: > 0 } pt && pt[^1] is '.' or '?' or '!' or ':')
        {
            return true;
        }

        return false;
    }

    private static (TextBlockKind Kind, int? HeadingLevel) ClassifyBlock(
        string text,
        int lineCount,
        double fontSize,
        bool isBold,
        double bodyMedianFont,
        bool isHeaderFooter)
    {
        if (isHeaderFooter)
            return (TextBlockKind.HeaderFooter, null);

        if (FigureNumberNormalizer.TryParseFigureCaption(text, out _))
        {
            return (TextBlockKind.Caption, null);
        }

        if (ListItemPrefixRegex().IsMatch(text))
            return (TextBlockKind.ListItem, null);

        double ratio = bodyMedianFont > 0 ? fontSize / bodyMedianFont : 1.0;
        bool shortBlock = lineCount <= 3 && text.Length <= 160;

        if (ratio >= 1.55 && shortBlock) return (TextBlockKind.Heading, 1);
        if (ratio >= 1.30 && shortBlock) return (TextBlockKind.Heading, 2);
        if (ratio >= 1.14 && shortBlock) return (TextBlockKind.Heading, 3);
        if (ratio >= 1.04 && isBold && shortBlock && text.Length <= 120 && !text.EndsWith('.'))
            return (TextBlockKind.Heading, 3);

        if (isBold && shortBlock && text.Length <= 110 && !text.EndsWith('.'))
        {
            if (NumberedHeadingRegex().IsMatch(text))
            {
                int dotCount = text.TakeWhile(c => !char.IsWhiteSpace(c)).Count(c => c == '.');
                return (TextBlockKind.Heading, Math.Clamp(dotCount + 2, 2, 4));
            }
            return (TextBlockKind.Heading, 4);
        }

        return (TextBlockKind.Paragraph, null);
    }

    private static string JoinGroupLines(List<ParsedTextSpan> lines, bool deHyphenate, bool normalizeLigatures)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            string part = lines[i].Text.Trim();
            if (part.Length == 0) continue;

            if (sb.Length == 0)
            {
                sb.Append(part);
                continue;
            }

            if (deHyphenate &&
                sb.Length >= 2 &&
                sb[^1] == '-' &&
                char.IsLetter(sb[^2]) &&
                char.IsLower(part[0]))
            {
                sb.Length--;
                sb.Append(part);
            }
            else
            {
                sb.Append(' ').Append(part);
            }
        }

        string text = sb.ToString();
        if (normalizeLigatures)
        {
            text = text
                .Replace("\uFB00", "ff", StringComparison.Ordinal)
                .Replace("\uFB01", "fi", StringComparison.Ordinal)
                .Replace("\uFB02", "fl", StringComparison.Ordinal)
                .Replace("\uFB03", "ffi", StringComparison.Ordinal)
                .Replace("\uFB04", "ffl", StringComparison.Ordinal)
                .Replace("\uFB05", "st", StringComparison.Ordinal)
                .Replace("\uFB06", "st", StringComparison.Ordinal);
        }

        return MultiSpaceRegex().Replace(text, " ").Trim();
    }

    private static double ComputeMedian(List<double> values, double fallback)
    {
        if (values.Count == 0) return fallback;
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) * 0.5;
    }

    private static string NormalizeHeaderKey(string text) =>
        DigitsRegex().Replace(text.Trim(), "#");

    [GeneratedRegex(@"^(?:[-–—]?\s*\d+\s*[-–—]?|[ivxlcdm]+|page\s+\d+(?:\s+of\s+\d+)?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BarePageNumberRegex();

    [GeneratedRegex(@"^(?:[•◦▪▫‣●○■□–—\-\*]\s+|\(?\d+[.)]\s+|\(?[a-z][.)]\s+)", RegexOptions.Compiled)]
    private static partial Regex ListItemPrefixRegex();

    [GeneratedRegex(@"^(?:Chapter\s+\d+|Section\s+\d+|\d+(?:\.\d+)*\s+[A-Z])", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NumberedHeadingRegex();

    [GeneratedRegex(@"\d+", RegexOptions.Compiled)]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();
}
