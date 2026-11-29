using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Melomg.Infrastructure.Pdf;

internal sealed class PdfToUnicodeMap
{
    public Dictionary<uint, string> CharMap { get; } = [];
    public HashSet<int> SourceByteLengths { get; } = [];
    public List<(uint Low, uint High, int ByteLength)> CodeSpaceRanges { get; } = [];

    private int[] GetOrderedSourceByteLengths()
    {
        if (SourceByteLengths.Count > 0)
        {
            var lengths = SourceByteLengths
                .Where(b => b is >= 1 and <= 4)
                .OrderByDescending(b => b)
                .ToArray();
            if (lengths.Length > 0)
                return lengths;
        }

        if (CharMap.Count > 0)
        {
            return
            [
                .. CharMap.Keys
                    .Select(k => k > 0xFFFFFF ? 4 : k > 0xFFFF ? 3 : k > 0xFF ? 2 : 1)
                    .Distinct()
                    .OrderByDescending(b => b)
            ];
        }

        return [2, 1];
    }

    private bool IsInCodeSpace(uint code, int byteLength)
    {
        for (int i = 0; i < CodeSpaceRanges.Count; i++)
        {
            var range = CodeSpaceRanges[i];
            if (range.ByteLength == byteLength && code >= range.Low && code <= range.High)
                return true;
        }
        return false;
    }

    public bool TryDecodeHex(string hex, out string text)
    {
        text = string.Empty;
        if (CharMap.Count == 0 || string.IsNullOrWhiteSpace(hex))
            return false;

        string s = string.Concat(hex.Where(Uri.IsHexDigit));
        if (s.Length == 0)
            return false;

        // PDF 1.7 §7.3.4.3: odd-length hex strings assume a trailing '0'
        if (s.Length % 2 != 0)
            s += '0';

        int[] byteLengthsDesc = GetOrderedSourceByteLengths();
        int fallbackByteLen = byteLengthsDesc[^1];

        var sb = new StringBuilder(s.Length / 2);
        bool anyMapped = false;
        int i = 0;

        while (i < s.Length)
        {
            bool consumed = false;

            // 1. Prefer longest matching entry in CharMap
            for (int bIdx = 0; bIdx < byteLengthsDesc.Length; bIdx++)
            {
                int byteLen = byteLengthsDesc[bIdx];
                int stride = byteLen * 2;
                if (i + stride > s.Length)
                    continue;

                if (uint.TryParse(s.AsSpan(i, stride), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint code) &&
                    CharMap.TryGetValue(code, out var mapped))
                {
                    sb.Append(mapped);
                    anyMapped = true;
                    i += stride;
                    consumed = true;
                    break;
                }
            }

            if (consumed)
                continue;

            // 2. Next check declared codespace ranges (e.g., 1-byte ASCII vs 2-byte CJK in mixed-width CMaps)
            if (CodeSpaceRanges.Count > 0)
            {
                for (int bIdx = 0; bIdx < byteLengthsDesc.Length; bIdx++)
                {
                    int byteLen = byteLengthsDesc[bIdx];
                    int stride = byteLen * 2;
                    if (i + stride > s.Length)
                        continue;

                    if (uint.TryParse(s.AsSpan(i, stride), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint code) &&
                        IsInCodeSpace(code, byteLen))
                    {
                        if (byteLen == 1 && code >= 0x20 && code <= 0x7E)
                            sb.Append((char)code);
                        i += stride;
                        consumed = true;
                        break;
                    }
                }

                if (consumed)
                    continue;
            }

            // 3. Fallback: consume smallest configured code unit width
            int stepByteLen = (i + fallbackByteLen * 2 <= s.Length) ? fallbackByteLen : 1;
            int stepStride = stepByteLen * 2;
            if (uint.TryParse(s.AsSpan(i, stepStride), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint fallbackCode) &&
                stepByteLen == 1 &&
                fallbackCode >= 0x20 &&
                fallbackCode <= 0x7E)
            {
                sb.Append((char)fallbackCode);
            }

            i += stepStride;
        }

        text = sb.ToString();
        return anyMapped && text.Length > 0;
    }

    public string MapLiteralBytes(string raw)
    {
        if (CharMap.Count == 0 || string.IsNullOrEmpty(raw))
            return raw;

        int[] byteLengthsDesc = GetOrderedSourceByteLengths();
        byte[] bytes = Encoding.Latin1.GetBytes(raw);

        var sb = new StringBuilder(raw.Length);
        int hits = 0;
        int i = 0;

        while (i < bytes.Length)
        {
            bool matched = false;
            for (int bIdx = 0; bIdx < byteLengthsDesc.Length; bIdx++)
            {
                int byteLen = byteLengthsDesc[bIdx];
                if (i + byteLen > bytes.Length)
                    continue;

                uint code = 0;
                for (int k = 0; k < byteLen; k++)
                    code = (code << 8) | bytes[i + k];

                if (CharMap.TryGetValue(code, out var mapped))
                {
                    sb.Append(mapped);
                    hits++;
                    i += byteLen;
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                sb.Append(raw[i]);
                i++;
            }
        }

        return hits > 0 ? sb.ToString() : raw;
    }
}

internal static partial class PdfToUnicodeDecoder
{
    internal static ParsedPageResources ResolvePageResources(
        byte[] pdfBytes,
        int pageObjId,
        Dictionary<int, PdfObjectEntry> objects)
    {
        var chain = new List<string>();
        int currId = pageObjId;
        var visited = new HashSet<int>();
        while (visited.Add(currId) && objects.TryGetValue(currId, out var obj))
        {
            chain.Add(obj.DictionaryText);
            var parentMatch = ParentRefRegex().Match(obj.DictionaryText);
            if (!parentMatch.Success || !int.TryParse(parentMatch.Groups[1].Value, out currId))
                break;
        }

        var imageNames = new HashSet<string>(StringComparer.Ordinal);
        var forms = new Dictionary<string, ParsedPdfFormXObject>(StringComparer.Ordinal);
        var fonts = new Dictionary<string, PdfToUnicodeMap>(StringComparer.Ordinal);

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            string? resText = HybridOnnxPdfIngestionEngine.ResolveSubDictionary(chain[i], "/Resources", objects);
            if (!string.IsNullOrWhiteSpace(resText))
                PopulateResourcesFromDict(pdfBytes, resText, objects, imageNames, forms, fonts);
        }

        if (imageNames.Count == 0 && forms.Count == 0 && fonts.Count == 0 && chain.Count > 0)
            PopulateResourcesFromDict(pdfBytes, chain[0], objects, imageNames, forms, fonts);

        return new ParsedPageResources(imageNames, forms, fonts);
    }

    internal static ParsedPageResources MergeFormResources(
        byte[] pdfBytes,
        string formDict,
        ParsedPageResources parent,
        Dictionary<int, PdfObjectEntry> objects)
    {
        string? resText = HybridOnnxPdfIngestionEngine.ResolveSubDictionary(formDict, "/Resources", objects);
        if (string.IsNullOrWhiteSpace(resText))
            return parent;

        var imageNames = new HashSet<string>(parent.ImageNames, StringComparer.Ordinal);
        var forms = new Dictionary<string, ParsedPdfFormXObject>(parent.Forms, StringComparer.Ordinal);
        var fonts = new Dictionary<string, PdfToUnicodeMap>(parent.ToUnicodeFonts, StringComparer.Ordinal);

        PopulateResourcesFromDict(pdfBytes, resText, objects, imageNames, forms, fonts);
        return new ParsedPageResources(imageNames, forms, fonts);
    }

    private static void PopulateResourcesFromDict(
        byte[] pdfBytes,
        string resourceText,
        Dictionary<int, PdfObjectEntry> objects,
        HashSet<string> imageNames,
        Dictionary<string, ParsedPdfFormXObject> forms,
        Dictionary<string, PdfToUnicodeMap> fonts)
    {
        string? xObjText = HybridOnnxPdfIngestionEngine.ResolveSubDictionary(resourceText, "/XObject", objects);
        if (!string.IsNullOrWhiteSpace(xObjText))
        {
            foreach (Match m in NamedRefRegex().Matches(xObjText))
            {
                string resName = "/" + m.Groups[1].Value;
                if (!int.TryParse(m.Groups[2].Value, out int objId)) continue;
                if (!objects.TryGetValue(objId, out var xObj)) continue;

                if (SubtypeImageRegex().IsMatch(xObj.DictionaryText))
                {
                    imageNames.Add(resName);
                }
                else if (SubtypeFormRegex().IsMatch(xObj.DictionaryText) && xObj.StreamOffset >= 0)
                {
                    double[] matrix = [1, 0, 0, 1, 0, 0];
                    var matMatch = MatrixRegex().Match(xObj.DictionaryText);
                    if (matMatch.Success)
                    {
                        var parsed = new double[6];
                        bool ok = true;
                        for (int k = 0; k < 6; k++)
                        {
                            if (!double.TryParse(matMatch.Groups[k + 1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[k]))
                            {
                                ok = false;
                                break;
                            }
                        }
                        if (ok) matrix = parsed;
                    }

                    forms[resName] = new ParsedPdfFormXObject(
                        matrix,
                        xObj.DictionaryText,
                        xObj.StreamOffset,
                        xObj.StreamLength);
                }
            }
        }

        string? fontText = HybridOnnxPdfIngestionEngine.ResolveSubDictionary(resourceText, "/Font", objects);
        if (!string.IsNullOrWhiteSpace(fontText))
        {
            foreach (Match m in NamedRefRegex().Matches(fontText))
            {
                string fontName = "/" + m.Groups[1].Value;
                if (!int.TryParse(m.Groups[2].Value, out int fontObjId)) continue;
                if (!objects.TryGetValue(fontObjId, out var fontObj)) continue;

                var toUnicodeMatch = ToUnicodeRefRegex().Match(fontObj.DictionaryText);
                if (!toUnicodeMatch.Success) continue;
                if (!int.TryParse(toUnicodeMatch.Groups[1].Value, out int cmapObjId)) continue;
                if (!objects.TryGetValue(cmapObjId, out var cmapObj) || cmapObj.StreamOffset < 0 || cmapObj.StreamLength <= 0) continue;

                var decodedCmap = HybridOnnxPdfIngestionEngine.DecodeStreamPayload(
                    cmapObj.DictionaryText,
                    new ReadOnlySpan<byte>(pdfBytes, cmapObj.StreamOffset, cmapObj.StreamLength));
                var map = ParseToUnicodeCMap(Encoding.Latin1.GetString(decodedCmap));
                if (map.CharMap.Count > 0)
                    fonts[fontName] = map;
            }
        }
    }

    internal static PdfToUnicodeMap ParseToUnicodeCMap(string cmapText)
    {
        var map = new PdfToUnicodeMap();

        static int CountHexDigits(string raw)
        {
            int count = 0;
            foreach (char ch in raw)
                if (Uri.IsHexDigit(ch)) count++;
            return count;
        }

        foreach (Match blk in CodeSpaceRangeBlockRegex().Matches(cmapText))
        {
            foreach (Match pair in HexPairRegex().Matches(blk.Groups[1].Value))
            {
                int hexLen = Math.Max(CountHexDigits(pair.Groups[1].Value), CountHexDigits(pair.Groups[2].Value));
                int byteLen = (hexLen + 1) / 2;
                if (byteLen is >= 1 and <= 4)
                {
                    map.SourceByteLengths.Add(byteLen);
                    if (uint.TryParse(pair.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint low) &&
                        uint.TryParse(pair.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint high) &&
                        high >= low)
                    {
                        map.CodeSpaceRanges.Add((low, high, byteLen));
                    }
                }
            }
        }

        foreach (Match blk in BfCharBlockRegex().Matches(cmapText))
        {
            var body = blk.Groups[1].Value;
            foreach (Match pair in HexPairRegex().Matches(body))
            {
                if (uint.TryParse(pair.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint src))
                {
                    int byteLen = (CountHexDigits(pair.Groups[1].Value) + 1) / 2;
                    if (byteLen is >= 1 and <= 4)
                        map.SourceByteLengths.Add(byteLen);

                    var dst = DecodeUtf16BeHex(pair.Groups[2].Value);
                    if (!string.IsNullOrEmpty(dst))
                        map.CharMap[src] = dst;
                }
            }
        }

        foreach (Match blk in BfRangeBlockRegex().Matches(cmapText))
        {
            foreach (Match m in BfRangeEntryRegex().Matches(blk.Groups[1].Value))
            {
                if (!uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint start) ||
                    !uint.TryParse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint end) ||
                    end < start)
                {
                    continue;
                }

                int byteLen = (Math.Max(CountHexDigits(m.Groups[1].Value), CountHexDigits(m.Groups[2].Value)) + 1) / 2;
                if (byteLen is >= 1 and <= 4)
                    map.SourceByteLengths.Add(byteLen);

                if (m.Groups["arr"].Success)
                {
                    var entries = SingleHexTokenRegex().Matches(m.Groups["arr"].Value);
                    uint code = start;
                    foreach (Match entry in entries)
                    {
                        if (code > end) break;
                        var text = DecodeUtf16BeHex(entry.Groups[1].Value);
                        if (!string.IsNullOrEmpty(text))
                            map.CharMap[code] = text;
                        code++;
                    }
                }
                else if (m.Groups["dst"].Success && end - start <= 512)
                {
                    string baseText = DecodeUtf16BeHex(m.Groups["dst"].Value);
                    if (baseText.Length > 0 &&
                        (!char.IsSurrogate(baseText[0]) || (baseText.Length >= 2 && char.IsSurrogatePair(baseText, 0))))
                    {
                        int baseChar = char.ConvertToUtf32(baseText, 0);
                        for (uint c = start; c <= end; c++)
                        {
                            int cp = baseChar + (int)(c - start);
                            if (cp >= 0 && cp <= 0x10FFFF && (cp < 0xD800 || cp > 0xDFFF))
                                map.CharMap[c] = char.ConvertFromUtf32(cp);
                        }
                    }
                }
            }
        }

        return map;
    }

    internal static string DecodeUtf16BeHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length % 2 != 0)
            return string.Empty;

        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                return string.Empty;
        }

        if (bytes.Length == 1)
            return ((char)bytes[0]).ToString();

        return Encoding.BigEndianUnicode.GetString(bytes);
    }

    internal static string DecodeTextOperand(string rawToken, PdfToUnicodeMap? cmap)
    {
        if (rawToken.StartsWith('(') && rawToken.EndsWith(')') && rawToken.Length >= 2)
        {
            string lit = HybridOnnxPdfIngestionEngine.UnescapePdfString(rawToken[1..^1]);
            return cmap is not null ? cmap.MapLiteralBytes(lit) : lit;
        }

        if (rawToken.StartsWith('<') && rawToken.EndsWith('>') && rawToken.Length >= 3 && !rawToken.StartsWith("<<", StringComparison.Ordinal))
        {
            string hex = rawToken[1..^1];
            if (cmap is not null && cmap.TryDecodeHex(hex, out var mapped))
                return mapped;
            return DecodeAsciiFallbackHex(hex);
        }

        return string.Empty;
    }

    internal static string DecodeTjArrayOperand(string rawArray, PdfToUnicodeMap? cmap)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < rawArray.Length)
        {
            if (rawArray[i] == '(')
            {
                i++;
                int start = i;
                int depth = 1;
                while (i < rawArray.Length && depth > 0)
                {
                    if (rawArray[i] == '\\' && i + 1 < rawArray.Length)
                    {
                        i += 2;
                    }
                    else
                    {
                        if (rawArray[i] == '(') depth++;
                        else if (rawArray[i] == ')') depth--;
                        if (depth > 0) i++;
                        else break;
                    }
                }
                string lit = HybridOnnxPdfIngestionEngine.UnescapePdfString(rawArray[start..i]);
                sb.Append(cmap is not null ? cmap.MapLiteralBytes(lit) : lit);
                if (i < rawArray.Length && rawArray[i] == ')') i++;
            }
            else if (rawArray[i] == '<')
            {
                int end = rawArray.IndexOf('>', i + 1);
                if (end < 0) break;
                string hex = rawArray[(i + 1)..end];
                if (cmap is not null && cmap.TryDecodeHex(hex, out var mapped))
                    sb.Append(mapped);
                else
                    sb.Append(DecodeAsciiFallbackHex(hex));
                i = end + 1;
            }
            else if (char.IsDigit(rawArray[i]) || rawArray[i] == '-')
            {
                int numStart = i;
                i++;
                while (i < rawArray.Length && (char.IsDigit(rawArray[i]) || rawArray[i] == '.'))
                    i++;
                if (double.TryParse(rawArray[numStart..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double kern) && kern < -120)
                    sb.Append(' ');
            }
            else
            {
                i++;
            }
        }
        return sb.ToString();
    }

    private static string DecodeAsciiFallbackHex(string hex)
    {
        string s = string.Concat(hex.Where(Uri.IsHexDigit));
        if (s.Length == 0) return string.Empty;
        if (s.Length % 2 != 0) s += '0';
        var sb = new StringBuilder(s.Length / 2);
        for (int i = 0; i < s.Length; i += 2)
        {
            if (byte.TryParse(s.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b) && b >= 0x20 && b <= 0x7E)
                sb.Append((char)b);
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"/Parent\s+(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex ParentRefRegex();

    [GeneratedRegex(@"/([A-Za-z0-9_+.\-]+)\s+(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex NamedRefRegex();

    [GeneratedRegex(@"/Matrix\s*\[\s*(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s*\]", RegexOptions.Compiled)]
    private static partial Regex MatrixRegex();

    [GeneratedRegex(@"/ToUnicode\s+(\d+)\s+\d+\s+R\b", RegexOptions.Compiled)]
    private static partial Regex ToUnicodeRefRegex();

    [GeneratedRegex(@"begincodespacerange\s*(.*?)\s*endcodespacerange", RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex CodeSpaceRangeBlockRegex();

    [GeneratedRegex(@"beginbfchar\s*(.*?)\s*endbfchar", RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex BfCharBlockRegex();

    [GeneratedRegex(@"beginbfrange\s*(.*?)\s*endbfrange", RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex BfRangeBlockRegex();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>", RegexOptions.Compiled)]
    private static partial Regex HexPairRegex();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*(?:\[(?<arr>.*?)\]|<(?<dst>[0-9A-Fa-f]+)>)", RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex BfRangeEntryRegex();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>", RegexOptions.Compiled)]
    private static partial Regex SingleHexTokenRegex();

    [GeneratedRegex(@"/Subtype\s*/Image\b", RegexOptions.Compiled)]
    private static partial Regex SubtypeImageRegex();

    [GeneratedRegex(@"/Subtype\s*/Form\b", RegexOptions.Compiled)]
    private static partial Regex SubtypeFormRegex();
}
