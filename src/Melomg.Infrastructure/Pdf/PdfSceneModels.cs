using Melomg.Domain.Documents;

namespace Melomg.Infrastructure.Pdf;

public sealed record ParsedImagePlacement(BoundingBox Box);

public sealed record ParsedVectorShape(
    bool IsRectangle,
    BoundingBox Bounds,
    int SegmentCount);

public sealed record ParsedTextSpan(
    double X,
    double Y,
    double Width,
    double FontSize,
    string Text,
    double Height = 0)
{
    public double EffectiveHeight => Height > 0 ? Height : Math.Max(8.0, FontSize * 1.18);
    public double Bottom => Y + EffectiveHeight;
    public double Right => X + Width;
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
    Dictionary<string, PdfToUnicodeMap> ToUnicodeFonts);

internal sealed record PageCaptionAnchor(
    string Text,
    BoundingBox Box,
    ParsedFigureCaption Parsed);
