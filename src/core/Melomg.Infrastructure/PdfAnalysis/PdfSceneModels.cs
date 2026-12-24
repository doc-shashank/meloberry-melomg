using Melomg.Domain.Documents;

namespace Melomg.Infrastructure.PdfAnalysis;

public sealed record ParsedImagePlacement(BoundingBox Box);

public sealed record ParsedVectorSegment(double X1, double Y1, double X2, double Y2);

public sealed record ParsedVectorShape(
    bool IsRectangle,
    BoundingBox Bounds,
    int SegmentCount,
    IReadOnlyList<ParsedVectorSegment>? Segments = null,
    bool IsFilled = false);

public sealed record ParsedTextSpan(
    double X,
    double Y,
    double Width,
    double FontSize,
    string Text,
    double Height = 0,
    PdfQuad? Quad = null,
    string? FontName = null,
    bool IsBold = false,
    bool IsItalic = false)
{
    public double EffectiveHeight => Height > 0 ? Height : Math.Max(8.0, FontSize * 1.18);
    public double Bottom => Y + EffectiveHeight;
    public double Right => X + Width;
}

internal sealed record ParsedFontInfo(
    string FontName,
    string? BaseFont,
    bool IsBold,
    bool IsItalic,
    bool IsComposite,
    int FirstChar,
    double[]? SimpleWidths,
    double DefaultWidth,
    Dictionary<uint, double>? CidWidths,
    PdfToUnicodeMap? ToUnicode)
{
    public double EstimateAdvanceThousandths(ReadOnlySpan<byte> rawBytes, string decodedText, double charSpacing, double wordSpacing, double fontSize)
    {
        double totalThousandths = 0.0;
        int glyphCount = 0;

        if (SimpleWidths is not null && !IsComposite && rawBytes.Length > 0)
        {
            for (int i = 0; i < rawBytes.Length; i++)
            {
                int code = rawBytes[i];
                int idx = code - FirstChar;
                double w = (idx >= 0 && idx < SimpleWidths.Length) ? SimpleWidths[idx] : DefaultWidth;
                if (w <= 0) w = DefaultWidth;
                totalThousandths += w;
                glyphCount++;
                if (code == 32 && fontSize > 0)
                    totalThousandths += (wordSpacing / fontSize) * 1000.0;
            }
        }
        else if (CidWidths is not null && rawBytes.Length > 0)
        {
            int stride = ToUnicode is { SourceByteLengths.Count: > 0 } && ToUnicode.SourceByteLengths.Contains(2) ? 2 : 1;
            for (int i = 0; i < rawBytes.Length; i += stride)
            {
                uint code = 0;
                int step = Math.Min(stride, rawBytes.Length - i);
                for (int k = 0; k < step; k++)
                    code = (code << 8) | rawBytes[i + k];

                double w = CidWidths.TryGetValue(code, out double cw) ? cw : DefaultWidth;
                totalThousandths += w;
                glyphCount++;
                if (code == 32 && fontSize > 0)
                    totalThousandths += (wordSpacing / fontSize) * 1000.0;
            }
        }
        else
        {
            foreach (char ch in decodedText)
            {
                totalThousandths += EstimateProportionalCharWidthThousandths(ch);
                glyphCount++;
                if (ch == ' ' && fontSize > 0)
                    totalThousandths += (wordSpacing / fontSize) * 1000.0;
            }
        }

        if (glyphCount > 0 && fontSize > 0 && Math.Abs(charSpacing) > 1e-6)
            totalThousandths += glyphCount * (charSpacing / fontSize) * 1000.0;

        return Math.Max(0, totalThousandths);
    }

    public static double EstimateProportionalCharWidthThousandths(char ch) => 500.0;
}

public sealed record ParsedPdfFormXObject(
    double[] Matrix,
    string DictionaryText,
    int StreamOffset,
    int StreamLength);

public sealed record ParsedPageScene(
    PdfPageInfo PageInfo,
    IReadOnlyList<ParsedImagePlacement> ImagePlacements,
    IReadOnlyList<ParsedVectorShape> VectorShapes,
    IReadOnlyList<ParsedTextSpan> TextSpans);

internal sealed record ParsedPageResources(
    HashSet<string> ImageNames,
    Dictionary<string, ParsedPdfFormXObject> Forms,
    Dictionary<string, PdfToUnicodeMap> ToUnicodeFonts,
    Dictionary<string, ParsedFontInfo>? Fonts = null);

internal sealed record PageCaptionAnchor(
    string Text,
    BoundingBox Box,
    ParsedFigureCaption Parsed);
