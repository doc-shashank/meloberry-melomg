using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Infrastructure.PdfAnalysis;

internal sealed record PdfObjectEntry(
    int ObjectNumber,
    string DictionaryText,
    int StreamOffset,
    int StreamLength,
    int FileOffset = 0);

internal sealed record PdfDocumentIndex(
    string SuggestedTitle,
    Dictionary<int, PdfObjectEntry> Objects,
    double[] DefaultMediaBox,
    List<int> OrderedPageIds);

internal sealed class PdfStreamLimitExceededException(string message) : IOException(message);

internal static partial class PdfObjectScanner
{
    private const int MaxDecompressedStreamBytes = 64 * 1024 * 1024;

    internal static Result<PdfDocumentIndex> BuildPdfDocumentIndex(byte[] pdfBytes, string pdfPath)
    {
        var objects = ScanIndirectObjectsLazy(pdfBytes);
        if (objects.Count == 0)
            return DocumentErrors.InvalidPdfFormat(pdfPath, "No indirect PDF objects found.");

        try
        {
            UnpackObjectStreams(pdfBytes, objects);
        }
        catch (PdfStreamLimitExceededException ex)
        {
            return DocumentErrors.InvalidPdfFormat(pdfPath, ex.Message);
        }

        string suggestedTitle = ExtractDocumentTitle(pdfBytes, objects, Path.GetFileNameWithoutExtension(pdfPath));

        int? catalogPagesRootId = ResolveCatalogPagesRootId(pdfBytes, objects);
        double[] defaultMediaBox = [0, 0, 612, 792];
        if (catalogPagesRootId.HasValue &&
            objects.TryGetValue(catalogPagesRootId.Value, out var catalogPagesObj) &&
            TryParseMediaBox(catalogPagesObj.DictionaryText, out var catalogRootBox))
        {
            defaultMediaBox = catalogRootBox;
        }
        else
        {
            foreach (var obj in objects.Values)
            {
                if (PagesTypeRegex().IsMatch(obj.DictionaryText) &&
                    TryParseMediaBox(obj.DictionaryText, out var rootBox))
                {
                    defaultMediaBox = rootBox;
                    break;
                }
            }
        }

        var orderedPageIds = ResolvePageOrder(objects, catalogPagesRootId);
        if (orderedPageIds.Count == 0)
            return DocumentErrors.InvalidPdfFormat(pdfPath, "No /Type /Page definitions found in PDF.");

        return new PdfDocumentIndex(suggestedTitle, objects, defaultMediaBox, orderedPageIds);
    }

    internal static Dictionary<int, PdfObjectEntry> ScanIndirectObjectsLazy(byte[] pdfBytes)
    {
        var objects = new Dictionary<int, PdfObjectEntry>();
        int len = pdfBytes.Length;
        int i = 0;

        while (i < len - 6)
        {
            if (!TryMatchObjHeaderAt(pdfBytes, i, out int objNum, out int bodyStart))
            {
                i++;
                continue;
            }

            int objStartOffset = i;

            // Advance to 'stream' or 'endobj' inside dictionary/non-stream region
            int dictEnd = bodyStart;
            int streamOffset = -1;
            int streamLength = 0;
            bool foundStream = false;

            int parenDepth = 0;
            bool inComment = false;
            while (dictEnd < len)
            {
                byte b = pdfBytes[dictEnd];
                if (inComment)
                {
                    if (b is (byte)'\r' or (byte)'\n')
                        inComment = false;
                    dictEnd++;
                    continue;
                }

                if (parenDepth > 0)
                {
                    if (b == '\\')
                    {
                        dictEnd = Math.Min(len, dictEnd + 2);
                        continue;
                    }
                    if (b == '(') parenDepth++;
                    else if (b == ')') parenDepth--;
                    dictEnd++;
                    continue;
                }

                if (b == '%')
                {
                    inComment = true;
                    dictEnd++;
                    continue;
                }

                if (b == '(')
                {
                    parenDepth = 1;
                    dictEnd++;
                    continue;
                }

                if (MatchesKeywordAt(pdfBytes, dictEnd, "stream"u8) &&
                    (dictEnd == bodyStart || IsKeywordBoundaryBefore(pdfBytes[dictEnd - 1])) &&
                    dictEnd + 6 < len && (pdfBytes[dictEnd + 6] == '\r' || pdfBytes[dictEnd + 6] == '\n'))
                {
                    foundStream = true;
                    break;
                }

                if (MatchesKeywordAt(pdfBytes, dictEnd, "endobj"u8) &&
                    (dictEnd == bodyStart || IsKeywordBoundaryBefore(pdfBytes[dictEnd - 1])) &&
                    (dictEnd + 6 >= len || IsDelimiterOrSpace(pdfBytes[dictEnd + 6])))
                {
                    break;
                }

                dictEnd++;
            }

            string dictText = Encoding.Latin1.GetString(pdfBytes, bodyStart, Math.Max(0, dictEnd - bodyStart));

            if (foundStream)
            {
                int sStart = dictEnd + 6;
                if (sStart < len && pdfBytes[sStart] == '\r') sStart++;
                if (sStart < len && pdfBytes[sStart] == '\n') sStart++;

                if (TryParseIntEntry(dictText, "/Length", out int declaredLen) &&
                    declaredLen >= 0 &&
                    sStart + declaredLen <= len)
                {
                    streamOffset = sStart;
                    streamLength = declaredLen;
                    i = sStart + declaredLen;
                    int afterEndStream = FindBytes(pdfBytes, "endstream"u8, i, Math.Min(len, i + 32));
                    if (afterEndStream >= 0)
                        i = afterEndStream + 9;
                }
                else
                {
                    int endStreamPos = FindBytes(pdfBytes, "endstream"u8, sStart, len);
                    if (endStreamPos >= sStart)
                    {
                        int sEnd = endStreamPos;
                        if (sEnd > sStart && pdfBytes[sEnd - 1] == '\n') sEnd--;
                        if (sEnd > sStart && pdfBytes[sEnd - 1] == '\r') sEnd--;
                        streamOffset = sStart;
                        streamLength = Math.Max(0, sEnd - sStart);
                        i = endStreamPos + 9;
                    }
                    else
                    {
                        i = sStart;
                    }
                }
            }
            else
            {
                i = Math.Min(len, dictEnd + 6);
            }

            objects[objNum] = new PdfObjectEntry(objNum, dictText, streamOffset, streamLength, objStartOffset);
        }

        return objects;
    }

    internal static void UnpackObjectStreams(byte[] pdfBytes, Dictionary<int, PdfObjectEntry> objects)
    {
        var objStreams = objects.Values
            .Where(o => o.StreamOffset >= 0 && o.DictionaryText.Contains("/ObjStm", StringComparison.Ordinal))
            .OrderBy(o => o.FileOffset)
            .ToList();

        foreach (var stm in objStreams)
        {
            if (!TryParseIntEntry(stm.DictionaryText, "/N", out int count) || count <= 0)
                continue;
            if (!TryParseIntEntry(stm.DictionaryText, "/First", out int firstOffset) || firstOffset <= 0)
                continue;

            var rawSlice = new ReadOnlySpan<byte>(pdfBytes, stm.StreamOffset, stm.StreamLength);
            byte[] decoded = DecodeStreamPayload(stm.DictionaryText, rawSlice);
            if (decoded.Length <= firstOffset)
                continue;

            string headerText = Encoding.Latin1.GetString(decoded, 0, firstOffset);
            var headerTokens = headerText.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (headerTokens.Length < count * 2)
                count = headerTokens.Length / 2;

            var entries = new List<(int ObjNum, int Start)>(count);
            for (int k = 0; k < count; k++)
            {
                if (int.TryParse(headerTokens[k * 2], out int objId) &&
                    int.TryParse(headerTokens[k * 2 + 1], out int relOff))
                {
                    entries.Add((objId, firstOffset + relOff));
                }
            }

            for (int k = 0; k < entries.Count; k++)
            {
                int start = entries[k].Start;
                if (start < 0 || start >= decoded.Length)
                    continue;

                int rawEnd = (k + 1 < entries.Count) ? entries[k + 1].Start : decoded.Length;
                int end = Math.Min(rawEnd, decoded.Length);
                if (end <= start)
                    continue;

                string objText = Encoding.Latin1.GetString(decoded, start, end - start);
                if (!objects.TryGetValue(entries[k].ObjNum, out var existing) || stm.FileOffset > existing.FileOffset)
                    objects[entries[k].ObjNum] = new PdfObjectEntry(entries[k].ObjNum, objText, -1, 0, stm.FileOffset);
            }
        }
    }

    internal static byte[] DecodeStreamPayload(string dictText, ReadOnlySpan<byte> raw)
    {
        if (raw.Length == 0)
            return [];

        byte[] data = raw.ToArray();
        if (dictText.Contains("/FlateDecode", StringComparison.Ordinal))
            data = DecompressFlate(data);

        if (TryParseIntEntry(dictText, "/Predictor", out int predictor) && predictor > 1)
        {
            int colors = TryParseIntEntry(dictText, "/Colors", out int c) && c > 0 ? c : 1;
            int bpc = TryParseIntEntry(dictText, "/BitsPerComponent", out int b) && b > 0 ? b : 8;
            int columns = TryParseIntEntry(dictText, "/Columns", out int cols) && cols > 0
                ? cols
                : (TryParseIntEntry(dictText, "/Width", out int w) && w > 0 ? w : 1);

            data = ApplyPredictor(data, predictor, colors, bpc, columns);
        }

        return data;
    }

    private static byte[] DecompressFlate(byte[] raw)
    {
        return TryDecompress(raw, zlib: true) ?? TryDecompress(raw, zlib: false) ?? [];

        static byte[]? TryDecompress(byte[] inputBytes, bool zlib)
        {
            try
            {
                using var input = new MemoryStream(inputBytes);
                using Stream decoder = zlib
                    ? new ZLibStream(input, CompressionMode.Decompress)
                    : new DeflateStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[16384];
                int total = 0;
                int read;
                while ((read = decoder.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (total + read > MaxDecompressedStreamBytes)
                        throw new PdfStreamLimitExceededException($"Decompressed PDF stream exceeds {MaxDecompressedStreamBytes} bytes limit.");
                    output.Write(buffer, 0, read);
                    total += read;
                }
                return output.ToArray();
            }
            catch (PdfStreamLimitExceededException)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }
    }

    private static byte[] ApplyPredictor(byte[] data, int predictor, int colors, int bpc, int columns)
    {
        int bytesPerPixel = Math.Max(1, (colors * bpc + 7) / 8);
        int rowBytes = Math.Max(1, (columns * colors * bpc + 7) / 8);

        if (predictor == 2)
        {
            // TIFF Horizontal Differencing Predictor
            var result = (byte[])data.Clone();
            int rows = result.Length / rowBytes;
            for (int r = 0; r < rows; r++)
            {
                int rowStart = r * rowBytes;
                for (int x = bytesPerPixel; x < rowBytes; x++)
                    result[rowStart + x] = (byte)(result[rowStart + x] + result[rowStart + x - bytesPerPixel]);
            }
            return result;
        }

        if (predictor >= 10)
        {
            // PNG Row Predictors (each scanline prefixed with 1 filter byte)
            int stride = rowBytes + 1;
            int rows = data.Length / stride;
            if (rows <= 0)
                return data;

            var output = new byte[rows * rowBytes];
            for (int r = 0; r < rows; r++)
            {
                int srcRow = r * stride;
                int dstRow = r * rowBytes;
                int prevRow = (r - 1) * rowBytes;
                byte filter = data[srcRow];

                for (int x = 0; x < rowBytes; x++)
                {
                    byte rawByte = data[srcRow + 1 + x];
                    byte left = x >= bytesPerPixel ? output[dstRow + x - bytesPerPixel] : (byte)0;
                    byte up = r > 0 ? output[prevRow + x] : (byte)0;
                    byte upLeft = (r > 0 && x >= bytesPerPixel) ? output[prevRow + x - bytesPerPixel] : (byte)0;

                    output[dstRow + x] = filter switch
                    {
                        0 => rawByte,
                        1 => (byte)(rawByte + left),
                        2 => (byte)(rawByte + up),
                        3 => (byte)(rawByte + ((left + up) >> 1)),
                        4 => (byte)(rawByte + PaethPredictor(left, up, upLeft)),
                        _ => rawByte
                    };
                }
            }
            return output;
        }

        return data;
    }

    private static byte PaethPredictor(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        if (pb <= pc) return b;
        return c;
    }

    private static bool TryMatchObjHeaderAt(byte[] data, int pos, out int objNum, out int bodyStart)
    {
        objNum = 0;
        bodyStart = 0;

        if (pos > 0 && data[pos - 1] is not (byte)'\n' and not (byte)'\r' and not (byte)' ' and not (byte)'\t')
            return false;

        if (data[pos] < '0' || data[pos] > '9')
            return false;

        int p = pos;
        long parsedObj = 0;
        while (p < data.Length && data[p] >= '0' && data[p] <= '9')
        {
            parsedObj = parsedObj * 10 + (data[p] - '0');
            if (parsedObj > int.MaxValue) return false;
            p++;
        }

        if (p >= data.Length || !IsSpaceByte(data[p])) return false;
        while (p < data.Length && IsSpaceByte(data[p])) p++;

        if (p >= data.Length || data[p] < '0' || data[p] > '9') return false;
        while (p < data.Length && data[p] >= '0' && data[p] <= '9') p++;

        if (p >= data.Length || !IsSpaceByte(data[p])) return false;
        while (p < data.Length && IsSpaceByte(data[p])) p++;

        if (p + 3 > data.Length || data[p] != 'o' || data[p + 1] != 'b' || data[p + 2] != 'j')
            return false;

        int after = p + 3;
        if (after < data.Length && !IsSpaceByte(data[after]) && data[after] != '<' && data[after] != '[' && data[after] != '/')
            return false;

        objNum = (int)parsedObj;
        bodyStart = after;
        return true;
    }

    private static bool IsSpaceByte(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static bool IsKeywordBoundaryBefore(byte b) =>
        IsSpaceByte(b) || b is (byte)'>' or (byte)'<' or (byte)'[' or (byte)']' or (byte)')' or (byte)'(';

    private static bool IsDelimiterOrSpace(byte b) =>
        IsKeywordBoundaryBefore(b) || b == (byte)'/';

    private static bool MatchesKeywordAt(byte[] data, int pos, ReadOnlySpan<byte> keyword)
    {
        if (pos + keyword.Length > data.Length) return false;
        return data.AsSpan(pos, keyword.Length).SequenceEqual(keyword);
    }

    private static int FindBytes(byte[] data, ReadOnlySpan<byte> needle, int start, int limit)
    {
        int end = Math.Min(limit, data.Length - needle.Length + 1);
        for (int i = start; i < end; i++)
        {
            if (data.AsSpan(i, needle.Length).SequenceEqual(needle))
                return i;
        }
        return -1;
    }

    private static int? ResolveCatalogPagesRootId(byte[] pdfBytes, Dictionary<int, PdfObjectEntry> objects)
    {
        int? catalogId = null;

        int tailLen = Math.Min(pdfBytes.Length, 65536);
        string tailText = Encoding.Latin1.GetString(pdfBytes, pdfBytes.Length - tailLen, tailLen);
        var tailRoots = RootRefRegex().Matches(tailText);
        for (int i = tailRoots.Count - 1; i >= 0; i--)
        {
            if (int.TryParse(tailRoots[i].Groups[1].Value, out int parsedRoot) && objects.ContainsKey(parsedRoot))
            {
                catalogId = parsedRoot;
                break;
            }
        }

        if (!catalogId.HasValue)
        {
            foreach (var xrefObj in objects.Values
                .Where(o => XRefTypeRegex().IsMatch(o.DictionaryText))
                .OrderByDescending(o => o.FileOffset))
            {
                var m = RootRefRegex().Match(xrefObj.DictionaryText);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int parsedRoot) && objects.ContainsKey(parsedRoot))
                {
                    catalogId = parsedRoot;
                    break;
                }
            }
        }

        if (!catalogId.HasValue)
        {
            var catObj = objects.Values
                .Where(o => CatalogTypeRegex().IsMatch(o.DictionaryText))
                .OrderByDescending(o => o.FileOffset)
                .FirstOrDefault();
            if (catObj is not null)
                catalogId = catObj.ObjectNumber;
        }

        if (catalogId.HasValue && objects.TryGetValue(catalogId.Value, out var catalog))
        {
            var pagesMatch = PagesRefRegex().Match(catalog.DictionaryText);
            if (pagesMatch.Success && int.TryParse(pagesMatch.Groups[1].Value, out int pagesRootId) && objects.ContainsKey(pagesRootId))
                return pagesRootId;
        }

        return null;
    }

    private static List<int> ResolvePageOrder(Dictionary<int, PdfObjectEntry> objects, int? catalogPagesRootId = null)
    {
        var pageSet = objects.Values
            .Where(o => PageTypeRegex().IsMatch(o.DictionaryText))
            .Select(o => o.ObjectNumber)
            .ToHashSet();

        if (pageSet.Count == 0)
            return [];

        var ordered = new List<int>();
        var visitedNodes = new HashSet<int>();

        void Traverse(int nodeId)
        {
            if (!visitedNodes.Add(nodeId) || !objects.TryGetValue(nodeId, out var obj))
                return;

            if (pageSet.Contains(nodeId))
            {
                ordered.Add(nodeId);
                return;
            }

            var kidsMatch = KidsArrayRegex().Match(obj.DictionaryText);
            if (!kidsMatch.Success)
                return;

            foreach (Match refMatch in IndirectRefRegex().Matches(kidsMatch.Groups[1].Value))
            {
                if (int.TryParse(refMatch.Groups[1].Value, out int childId))
                    Traverse(childId);
            }
        }

        if (catalogPagesRootId.HasValue)
        {
            Traverse(catalogPagesRootId.Value);
        }
        else
        {
            var pagesRoots = objects.Values
                .Where(o => PagesTypeRegex().IsMatch(o.DictionaryText))
                .OrderBy(o => o.DictionaryText.Contains("/Parent", StringComparison.Ordinal) ? 1 : 0)
                .ThenBy(o => o.ObjectNumber)
                .ToList();

            if (pagesRoots.Count > 0)
                Traverse(pagesRoots[0].ObjectNumber);
        }

        if (ordered.Count == 0)
        {
            foreach (int id in pageSet.OrderBy(x => x))
            {
                if (!ordered.Contains(id))
                    ordered.Add(id);
            }
        }

        return ordered;
    }

    internal static int ResolvePageRotation(int pageObjId, Dictionary<int, PdfObjectEntry> objects) =>
        WalkPageParentChain(pageObjId, objects, static dict =>
            TryParseIntEntry(dict, "/Rotate", out int rot) ? rot : (int?)null) ?? 0;

    private static bool TryWalkPageParentChain<T>(
        int startObjId,
        Dictionary<int, PdfObjectEntry> objects,
        Func<string, (bool Found, T Value)> selector,
        out T result)
    {
        int currId = startObjId;
        var visited = new HashSet<int>();
        while (visited.Add(currId) && objects.TryGetValue(currId, out var obj))
        {
            var (found, value) = selector(obj.DictionaryText);
            if (found)
            {
                result = value;
                return true;
            }

            var parentMatch = ParentRefRegex().Match(obj.DictionaryText);
            if (!parentMatch.Success || !int.TryParse(parentMatch.Groups[1].Value, out currId))
                break;
        }
        result = default!;
        return false;
    }

    private static T? WalkPageParentChain<T>(
        int startObjId,
        Dictionary<int, PdfObjectEntry> objects,
        Func<string, T?> selector) where T : struct =>
        TryWalkPageParentChain(startObjId, objects, d => selector(d) is { } v ? (true, v) : (false, default), out var found)
            ? found
            : null;

    internal static double[] ResolvePageVisibleBox(
        int pageObjId,
        Dictionary<int, PdfObjectEntry> objects,
        double[] defaultMediaBox) =>
        TryWalkPageParentChain(pageObjId, objects, static d => TryParseBoxRegex(d, CropBoxRegex(), out var c) ? (true, c) : (false, default!), out var crop)
            ? crop
            : TryWalkPageParentChain(pageObjId, objects, static d => TryParseBoxRegex(d, MediaBoxRegex(), out var m) ? (true, m) : (false, default!), out var media)
                ? media
                : defaultMediaBox;

    internal static bool TryParseBoxRegex(string dict, Regex regex, out double[] box)
    {
        box = [0, 0, 612, 792];
        var m = regex.Match(dict);
        if (!m.Success)
            return false;

        for (int i = 0; i < 4; i++)
        {
            if (!double.TryParse(m.Groups[i + 1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out box[i]))
                return false;
        }

        // PDF 1.7 §7.9.5: rectangles may specify any two diagonally opposite corners
        double x1 = box[0], y1 = box[1], x2 = box[2], y2 = box[3];
        box = [Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2)];
        return true;
    }

    private static bool TryParseMediaBox(string dict, out double[] box) =>
        TryParseBoxRegex(dict, CropBoxRegex(), out box) || TryParseBoxRegex(dict, MediaBoxRegex(), out box);

    internal static string? ResolveSubDictionary(string parentDict, string key, Dictionary<int, PdfObjectEntry> objects)
    {
        int afterKey = FindDictionaryKeyValueOffset(parentDict, key);
        if (afterKey < 0 || afterKey >= parentDict.Length)
            return null;

        var refMatch = LeadingIndirectRefRegex().Match(parentDict, afterKey);
        if (refMatch.Success && int.TryParse(refMatch.Groups[1].Value, out int targetId) && objects.TryGetValue(targetId, out var obj))
            return obj.DictionaryText;

        if (afterKey + 1 >= parentDict.Length || parentDict[afterKey] != '<' || parentDict[afterKey + 1] != '<')
            return null;

        int openIdx = afterKey;
        int depth = 0;
        int i = openIdx;
        while (i < parentDict.Length)
        {
            char ch = parentDict[i];
            if (ch == '(')
            {
                SkipBalancedParenLiteral(parentDict, ref i);
                continue;
            }

            if (ch == '%')
            {
                while (i < parentDict.Length && parentDict[i] != '\r' && parentDict[i] != '\n')
                    i++;
                continue;
            }

            if (ch == '<')
            {
                if (i + 1 < parentDict.Length && parentDict[i + 1] == '<')
                {
                    depth++;
                    i += 2;
                    continue;
                }

                // Single-angle hex string <...>: advance past closing '>' so e.g. << /ID <AABB>>> does not close early
                int closeAngle = parentDict.IndexOf('>', i + 1);
                i = closeAngle >= 0 ? closeAngle + 1 : i + 1;
                continue;
            }

            if (ch == '>' && i + 1 < parentDict.Length && parentDict[i + 1] == '>')
            {
                depth--;
                i += 2;
                if (depth == 0)
                    return parentDict[openIdx..i];
                continue;
            }

            i++;
        }

        return null;
    }

    internal static byte[] CollectPageContentStream(byte[] pdfBytes, string pageDict, Dictionary<int, PdfObjectEntry> objects)
    {
        byte[] DecodeRefArray(string refText)
        {
            using var ms = new MemoryStream();
            foreach (Match r in IndirectRefRegex().Matches(refText))
            {
                if (int.TryParse(r.Groups[1].Value, out int objId) &&
                    objects.TryGetValue(objId, out var streamObj) &&
                    streamObj.StreamOffset >= 0 &&
                    streamObj.StreamLength > 0)
                {
                    var decoded = DecodeStreamPayload(
                        streamObj.DictionaryText,
                        new ReadOnlySpan<byte>(pdfBytes, streamObj.StreamOffset, streamObj.StreamLength));
                    ms.Write(decoded, 0, decoded.Length);
                    ms.WriteByte((byte)'\n');
                }
            }
            return ms.ToArray();
        }

        var arrayMatch = ContentsArrayRegex().Match(pageDict);
        if (arrayMatch.Success)
            return DecodeRefArray(arrayMatch.Groups[1].Value);

        var singleMatch = ContentsSingleRefRegex().Match(pageDict);
        if (singleMatch.Success &&
            int.TryParse(singleMatch.Groups[1].Value, out int singleId) &&
            objects.TryGetValue(singleId, out var singleObj))
        {
            if (singleObj.StreamOffset >= 0 && singleObj.StreamLength > 0)
            {
                return DecodeStreamPayload(
                    singleObj.DictionaryText,
                    new ReadOnlySpan<byte>(pdfBytes, singleObj.StreamOffset, singleObj.StreamLength));
            }

            if (singleObj.DictionaryText.TrimStart().StartsWith('['))
                return DecodeRefArray(singleObj.DictionaryText);
        }

        return [];
    }

    internal static bool TryParseIntEntry(string dict, string key, out int value)
    {
        value = 0;
        int searchFrom = 0;
        while (searchFrom < dict.Length)
        {
            int valPos = FindDictionaryKeyValueOffset(dict, key, searchFrom);
            if (valPos < 0 || valPos >= dict.Length)
                return false;

            int p = valPos;
            if (dict[p] is '+' or '-')
                p++;

            int digitsStart = p;
            while (p < dict.Length && char.IsAsciiDigit(dict[p]))
                p++;

            if (p > digitsStart && (p >= dict.Length || IsPdfDelimiterOrWhitespace(dict[p])))
            {
                // Ensure this integer is not the object number of an indirect reference "N G R"
                int afterInt = p;
                while (afterInt < dict.Length && char.IsWhiteSpace(dict[afterInt]))
                    afterInt++;
                int genStart = afterInt;
                while (afterInt < dict.Length && char.IsAsciiDigit(dict[afterInt]))
                    afterInt++;
                bool isIndirectRef = false;
                if (afterInt > genStart && afterInt < dict.Length && char.IsWhiteSpace(dict[afterInt]))
                {
                    int rPos = afterInt;
                    while (rPos < dict.Length && char.IsWhiteSpace(dict[rPos]))
                        rPos++;
                    if (rPos < dict.Length && dict[rPos] == 'R' &&
                        (rPos + 1 >= dict.Length || IsPdfDelimiterOrWhitespace(dict[rPos + 1])))
                    {
                        isIndirectRef = true;
                    }
                }

                if (!isIndirectRef &&
                    int.TryParse(dict.AsSpan(valPos, p - valPos), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    return true;
                }
            }

            searchFrom = Math.Max(valPos + 1, p);
        }

        return false;
    }

    private static int FindDictionaryKeyValueOffset(string dict, string key, int startIndex = 0)
    {
        if (string.IsNullOrEmpty(dict) || string.IsNullOrEmpty(key) || startIndex >= dict.Length)
            return -1;

        int i = startIndex;
        while (i <= dict.Length - key.Length)
        {
            char ch = dict[i];
            if (ch == '(')
            {
                SkipBalancedParenLiteral(dict, ref i);
                continue;
            }

            if (ch == '%')
            {
                while (i < dict.Length && dict[i] != '\r' && dict[i] != '\n')
                    i++;
                continue;
            }

            if (ch == '<')
            {
                if (i + 1 < dict.Length && dict[i + 1] == '<')
                {
                    i += 2;
                    continue;
                }

                int closeAngle = dict.IndexOf('>', i + 1);
                i = closeAngle >= 0 ? closeAngle + 1 : i + 1;
                continue;
            }

            if (dict.AsSpan(i).StartsWith(key.AsSpan(), StringComparison.Ordinal))
            {
                int after = i + key.Length;
                if (after >= dict.Length || IsPdfDelimiterOrWhitespace(dict[after]))
                {
                    while (after < dict.Length && char.IsWhiteSpace(dict[after]))
                        after++;
                    return after;
                }
            }

            i++;
        }

        return -1;
    }

    private static bool IsPdfDelimiterOrWhitespace(char c) =>
        char.IsWhiteSpace(c) || c is '/' or '<' or '>' or '[' or ']' or '(' or ')' or '%';

    private static void SkipBalancedParenLiteral(string content, ref int i)
    {
        int depth = 1;
        i++;
        while (i < content.Length && depth > 0)
        {
            char ch = content[i++];
            if (ch == '\\' && i < content.Length)
                i++;
            else if (ch == '(')
                depth++;
            else if (ch == ')')
                depth--;
        }
    }

    private static string ExtractDocumentTitle(
        byte[] pdfBytes,
        Dictionary<int, PdfObjectEntry> objects,
        string fallbackTitle)
    {
        int tailLen = Math.Min(pdfBytes.Length, 65536);
        string tailText = Encoding.Latin1.GetString(pdfBytes, pdfBytes.Length - tailLen, tailLen);
        var tailMatches = InfoRefRegex().Matches(tailText);
        for (int i = tailMatches.Count - 1; i >= 0; i--)
        {
            if (int.TryParse(tailMatches[i].Groups[1].Value, out int infoId) &&
                objects.TryGetValue(infoId, out var infoObj) &&
                TryExtractPdfTitleString(infoObj.DictionaryText, out var infoTitle))
            {
                return infoTitle;
            }
        }

        foreach (var xrefObj in objects.Values
            .Where(o => XRefTypeRegex().IsMatch(o.DictionaryText))
            .OrderByDescending(o => o.FileOffset))
        {
            var m = InfoRefRegex().Match(xrefObj.DictionaryText);
            if (m.Success &&
                int.TryParse(m.Groups[1].Value, out int infoId) &&
                objects.TryGetValue(infoId, out var infoObj) &&
                TryExtractPdfTitleString(infoObj.DictionaryText, out var infoTitle))
            {
                return infoTitle;
            }
        }

        foreach (var obj in objects.Values)
        {
            if (!obj.DictionaryText.Contains("/Title", StringComparison.Ordinal))
                continue;
            if (OutlineNodeRegex().IsMatch(obj.DictionaryText))
                continue;
            if (TryExtractPdfTitleString(obj.DictionaryText, out var title))
                return title;
        }

        return fallbackTitle;
    }

    internal static bool TryExtractPdfTitleString(string dict, out string title)
    {
        title = string.Empty;
        var match = TitleKeyRegex().Match(dict);
        if (!match.Success)
            return false;

        int i = match.Index + match.Length;
        while (i < dict.Length && char.IsWhiteSpace(dict[i]))
            i++;

        if (i >= dict.Length)
            return false;

        string decoded;
        if (dict[i] == '(')
        {
            var sb = new StringBuilder();
            ReadBalancedParenLiteral(dict, ref i, sb);
            string token = sb.ToString();
            string inner = token.Length >= 2 && token[0] == '(' && token[^1] == ')'
                ? token[1..^1]
                : token.TrimStart('(');
            string unescaped = PdfContentStreamParser.UnescapePdfString(inner);
            decoded = DecodePdfStringBytes(Encoding.Latin1.GetBytes(unescaped));
        }
        else if (dict[i] == '<' && (i + 1 >= dict.Length || dict[i + 1] != '<'))
        {
            int end = dict.IndexOf('>', i + 1);
            if (end < 0)
                return false;

            string rawHex = dict[(i + 1)..end];
            var hexChars = new StringBuilder(rawHex.Length);
            foreach (char ch in rawHex)
            {
                if (Uri.IsHexDigit(ch))
                    hexChars.Append(ch);
            }
            if (hexChars.Length == 0)
                return false;
            if (hexChars.Length % 2 != 0)
                hexChars.Append('0');

            var bytes = new byte[hexChars.Length / 2];
            string hexStr = hexChars.ToString();
            for (int b = 0; b < bytes.Length; b++)
            {
                if (!byte.TryParse(hexStr.AsSpan(b * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[b]))
                    return false;
            }

            decoded = DecodePdfStringBytes(bytes);
        }
        else
        {
            return false;
        }

        decoded = decoded.Replace("\0", string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(decoded))
            return false;

        title = decoded;
        return true;
    }

    private static string DecodePdfStringBytes(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.Latin1.GetString(bytes);
    }

    internal static void ReadBalancedParenLiteral(string content, ref int i, StringBuilder sb)
    {
        sb.Append('(');
        int depth = 1;
        i++;
        while (i < content.Length && depth > 0)
        {
            char ch = content[i++];
            if (ch == '\\' && i < content.Length)
                sb.Append('\\').Append(content[i++]);
            else
            {
                if (ch == '(') depth++;
                else if (ch == ')') depth--;
                sb.Append(ch);
            }
        }
    }

    [GeneratedRegex(@"/Type\s*/Catalog\b", RegexOptions.Compiled)]
    private static partial Regex CatalogTypeRegex();

    [GeneratedRegex(@"/Type\s*/Pages\b", RegexOptions.Compiled)]
    private static partial Regex PagesTypeRegex();

    [GeneratedRegex(@"/Type\s*/Page\b", RegexOptions.Compiled)]
    private static partial Regex PageTypeRegex();

    [GeneratedRegex(@"/Root\s+(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex RootRefRegex();

    [GeneratedRegex(@"/Pages\s+(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex PagesRefRegex();

    [GeneratedRegex(@"/Kids\s*\[(.*?)\]", RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex KidsArrayRegex();

    [GeneratedRegex(@"(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex IndirectRefRegex();

    [GeneratedRegex(@"\G(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex LeadingIndirectRefRegex();

    [GeneratedRegex(@"/Contents\s*\[(.*?)\]", RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex ContentsArrayRegex();

    [GeneratedRegex(@"/Contents\s+(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex ContentsSingleRefRegex();

    [GeneratedRegex(@"/MediaBox\s*\[\s*(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s*\]", RegexOptions.Compiled)]
    private static partial Regex MediaBoxRegex();

    [GeneratedRegex(@"/CropBox\s*\[\s*(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s*\]", RegexOptions.Compiled)]
    private static partial Regex CropBoxRegex();

    [GeneratedRegex(@"/Info\s+(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex InfoRefRegex();

    [GeneratedRegex(@"/Type\s*/XRef\b", RegexOptions.Compiled)]
    private static partial Regex XRefTypeRegex();

    [GeneratedRegex(@"(?:/(?:Dest|Next|Prev|First|Last)(?=[\s/<\[(\r\n])|/Type\s*/Outlines\b)", RegexOptions.Compiled)]
    private static partial Regex OutlineNodeRegex();

    [GeneratedRegex(@"/Title(?=\s*[(<])", RegexOptions.Compiled)]
    private static partial Regex TitleKeyRegex();

    [GeneratedRegex(@"/Parent\s+(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex ParentRefRegex();
}
