using System.Globalization;
using System.Text;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;

namespace Melomg.Infrastructure.PdfAnalysis;

internal static class PdfContentStreamParser
{
    internal static Result<ParsedPageScene> ParseSinglePageScene(
        byte[] pdfBytes,
        PdfDocumentIndex docIndex,
        int pageObjId,
        int pageNum,
        string pdfPath)
    {
        try
        {
            var objects = docIndex.Objects;
            var pageObj = objects[pageObjId];

            double[] visibleBox = PdfObjectScanner.ResolvePageVisibleBox(pageObjId, objects, docIndex.DefaultMediaBox);
            double mbLeft = visibleBox[0];
            double mbBottom = visibleBox[1];
            double unrotW = Math.Max(1, visibleBox[2] - visibleBox[0]);
            double unrotH = Math.Max(1, visibleBox[3] - visibleBox[1]);
            int rotation = PdfObjectScanner.ResolvePageRotation(pageObjId, objects);
            int normRot = ((rotation % 360) + 360) % 360;
            bool swapAxes = normRot == 90 || normRot == 270;
            double pageW = swapAxes ? unrotH : unrotW;
            double pageH = swapAxes ? unrotW : unrotH;

            var pageInfo = PdfPageInfo.Create(pageNum, pageW, pageH, rotation);
            if (!pageInfo.IsSuccess)
                return pageInfo.Error!;

            var resources = PdfToUnicodeDecoder.ResolvePageResources(pdfBytes, pageObjId, objects);
            var contentBytes = PdfObjectScanner.CollectPageContentStream(pdfBytes, pageObj.DictionaryText, objects);
            var (placements, vectorShapes, textSpans) = ParsePageContentStream(
                pdfBytes,
                objects,
                contentBytes,
                mbLeft,
                mbBottom,
                unrotW,
                unrotH,
                normRot,
                resources);

            return new ParsedPageScene(pageInfo.Value, placements, vectorShapes, textSpans);
        }
        catch (PdfStreamLimitExceededException ex)
        {
            return DocumentErrors.InvalidPdfFormat(pdfPath, ex.Message);
        }
    }

    internal static (List<ParsedImagePlacement> Placements, List<ParsedVectorShape> Vectors, List<ParsedTextSpan> TextSpans)
        ParsePageContentStream(
            byte[] pdfBytes,
            Dictionary<int, PdfObjectEntry> objects,
            byte[] contentBytes,
            double mbLeft,
            double mbBottom,
            double unrotW,
            double unrotH,
            int rotationDegrees,
            ParsedPageResources pageResources)
    {
        var placements = new List<ParsedImagePlacement>();
        var vectors = new List<ParsedVectorShape>();
        var textSpans = new List<ParsedTextSpan>();

        ParseContentStreamRecursive(
            pdfBytes,
            objects,
            contentBytes,
            mbLeft,
            mbBottom,
            unrotW,
            unrotH,
            rotationDegrees,
            pageResources,
            initialCtm: [1, 0, 0, 1, 0, 0],
            depth: 0,
            placements,
            vectors,
            textSpans);

        return (placements, vectors, textSpans);
    }

    private static void ParseContentStreamRecursive(
        byte[] pdfBytes,
        Dictionary<int, PdfObjectEntry> objects,
        byte[] contentBytes,
        double mbLeft,
        double mbBottom,
        double unrotW,
        double unrotH,
        int rotationDegrees,
        ParsedPageResources resources,
        double[] initialCtm,
        int depth,
        List<ParsedImagePlacement> placements,
        List<ParsedVectorShape> vectors,
        List<ParsedTextSpan> textSpans)
    {
        if (contentBytes.Length == 0 || depth > 4)
            return;

        string streamText = Encoding.Latin1.GetString(contentBytes);
        var tokens = TokenizePdfContentStream(streamText);

        var graphicsStateStack = new Stack<(double[] Ctm, string? ActiveFontName, double FontSize, double TextLeading, double CharSpacing, double WordSpacing, double HorizScale)>();
        double[] ctm = [.. initialCtm];

        var currentSegments = new List<(double X1, double Y1, double X2, double Y2)>();
        var pendingRects = new List<BoundingBox>();
        bool hasCurrentPoint = false;
        double curX = 0, curY = 0;
        double startX = 0, startY = 0;

        bool inText = false;
        double fontSize = 11.0;
        double textLeading = 13.0;
        double charSpacing = 0.0;
        double wordSpacing = 0.0;
        double horizScale = 1.0;
        string? activeFontName = null;
        double[] textLineMatrix = [1, 0, 0, 1, 0, 0];
        double[] textMatrix = [1, 0, 0, 1, 0, 0];

        var operands = new List<string>(16);

        (double TopX, double TopY) MapPdfPointToTopLeft(double pdfX, double pdfY)
        {
            double ux = pdfX - mbLeft;
            double uy = pdfY - mbBottom;
            return rotationDegrees switch
            {
                90 => (uy, ux),
                180 => (unrotW - ux, uy),
                270 => (unrotH - uy, unrotW - ux),
                _ => (ux, unrotH - uy)
            };
        }

        BoundingBox ToTopLeftBox(double minPdfX, double minPdfY, double maxPdfX, double maxPdfY)
        {
            var p1 = MapPdfPointToTopLeft(minPdfX, minPdfY);
            var p2 = MapPdfPointToTopLeft(maxPdfX, minPdfY);
            var p3 = MapPdfPointToTopLeft(maxPdfX, maxPdfY);
            var p4 = MapPdfPointToTopLeft(minPdfX, maxPdfY);
            double left = Math.Max(0, Math.Min(Math.Min(p1.TopX, p2.TopX), Math.Min(p3.TopX, p4.TopX)));
            double top = Math.Max(0, Math.Min(Math.Min(p1.TopY, p2.TopY), Math.Min(p3.TopY, p4.TopY)));
            double right = Math.Max(left + 0.5, Math.Max(Math.Max(p1.TopX, p2.TopX), Math.Max(p3.TopX, p4.TopX)));
            double bottom = Math.Max(top + 0.5, Math.Max(Math.Max(p1.TopY, p2.TopY), Math.Max(p3.TopY, p4.TopY)));
            return new BoundingBox(Math.Round(left, 2), Math.Round(top, 2), Math.Round(right - left, 2), Math.Round(bottom - top, 2));
        }

        (double X, double Y) TransformPoint(double px, double py)
        {
            double tx = ctm[0] * px + ctm[2] * py + ctm[4];
            double ty = ctm[1] * px + ctm[3] * py + ctm[5];
            return (tx, ty);
        }

        (double TopX, double TopY) TransformToTopLeft(double px, double py)
        {
            var (tx, ty) = TransformPoint(px, py);
            return MapPdfPointToTopLeft(tx, ty);
        }

        void FlushPath(bool isFilled)
        {
            if (pendingRects.Count > 0)
            {
                foreach (var rect in pendingRects)
                    vectors.Add(new ParsedVectorShape(IsRectangle: true, rect, SegmentCount: 0, Segments: null, IsFilled: isFilled));
                pendingRects.Clear();
            }

            if (currentSegments.Count > 0)
            {
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;

                foreach (var s in currentSegments)
                {
                    minX = Math.Min(minX, Math.Min(s.X1, s.X2));
                    minY = Math.Min(minY, Math.Min(s.Y1, s.Y2));
                    maxX = Math.Max(maxX, Math.Max(s.X1, s.X2));
                    maxY = Math.Max(maxY, Math.Max(s.Y1, s.Y2));
                }

                if (minX <= maxX && minY <= maxY)
                {
                    var bounds = new BoundingBox(
                        Math.Round(Math.Max(0, minX), 2),
                        Math.Round(Math.Max(0, minY), 2),
                        Math.Round(Math.Max(0.5, maxX - minX), 2),
                        Math.Round(Math.Max(0.5, maxY - minY), 2));

                    var preservedSegs = currentSegments.Count <= 512
                        ? currentSegments.Select(s => new ParsedVectorSegment(
                            Math.Round(s.X1, 2), Math.Round(s.Y1, 2), Math.Round(s.X2, 2), Math.Round(s.Y2, 2))).ToArray()
                        : null;

                    vectors.Add(new ParsedVectorShape(IsRectangle: false, bounds, currentSegments.Count, preservedSegs, IsFilled: isFilled));
                }

                currentSegments.Clear();
            }

            hasCurrentPoint = false;
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            string tok = tokens[i];
            if (IsPdfOperator(tok))
            {
                switch (tok)
                {
                    case "q":
                        graphicsStateStack.Push(([.. ctm], activeFontName, fontSize, textLeading, charSpacing, wordSpacing, horizScale));
                        break;
                    case "Q":
                        if (graphicsStateStack.Count > 0)
                        {
                            var saved = graphicsStateStack.Pop();
                            ctm = saved.Ctm;
                            activeFontName = saved.ActiveFontName;
                            fontSize = saved.FontSize;
                            textLeading = saved.TextLeading;
                            charSpacing = saved.CharSpacing;
                            wordSpacing = saved.WordSpacing;
                            horizScale = saved.HorizScale;
                        }
                        break;
                    case "cm" when operands.Count >= 6:
                        if (TryParseDoubles(operands, 6, out var m))
                            ctm = MultiplyMatrix(m, ctm);
                        break;
                    case "re" when operands.Count >= 4:
                        if (TryParseDoubles(operands, 4, out var rVals))
                        {
                            var p1 = TransformPoint(rVals[0], rVals[1]);
                            var p2 = TransformPoint(rVals[0] + rVals[2], rVals[1]);
                            var p3 = TransformPoint(rVals[0] + rVals[2], rVals[1] + rVals[3]);
                            var p4 = TransformPoint(rVals[0], rVals[1] + rVals[3]);
                            double minX = Math.Min(Math.Min(p1.X, p2.X), Math.Min(p3.X, p4.X));
                            double maxX = Math.Max(Math.Max(p1.X, p2.X), Math.Max(p3.X, p4.X));
                            double minY = Math.Min(Math.Min(p1.Y, p2.Y), Math.Min(p3.Y, p4.Y));
                            double maxY = Math.Max(Math.Max(p1.Y, p2.Y), Math.Max(p3.Y, p4.Y));
                            pendingRects.Add(ToTopLeftBox(minX, minY, maxX, maxY));
                        }
                        break;
                    case "m" when operands.Count >= 2:
                        if (TryParseDoubles(operands, 2, out var mp))
                        {
                            var tl = TransformToTopLeft(mp[0], mp[1]);
                            curX = startX = tl.TopX;
                            curY = startY = tl.TopY;
                            hasCurrentPoint = true;
                        }
                        break;
                    case "l" when operands.Count >= 2:
                        if (TryParseDoubles(operands, 2, out var lp))
                        {
                            var tl = TransformToTopLeft(lp[0], lp[1]);
                            currentSegments.Add((curX, curY, tl.TopX, tl.TopY));
                            curX = tl.TopX;
                            curY = tl.TopY;
                            hasCurrentPoint = true;
                        }
                        break;
                    case "c" when operands.Count >= 6:
                        if (TryParseDoubles(operands, 6, out var cp))
                        {
                            var c1 = TransformToTopLeft(cp[0], cp[1]);
                            var c2 = TransformToTopLeft(cp[2], cp[3]);
                            var endPt = TransformToTopLeft(cp[4], cp[5]);
                            currentSegments.Add((curX, curY, (curX + c1.TopX) * 0.5, (curY + c1.TopY) * 0.5));
                            currentSegments.Add(((curX + c1.TopX) * 0.5, (curY + c1.TopY) * 0.5, (c2.TopX + endPt.TopX) * 0.5, (c2.TopY + endPt.TopY) * 0.5));
                            currentSegments.Add(((c2.TopX + endPt.TopX) * 0.5, (c2.TopY + endPt.TopY) * 0.5, endPt.TopX, endPt.TopY));
                            curX = endPt.TopX;
                            curY = endPt.TopY;
                        }
                        break;
                    case "v" or "y" when operands.Count >= 4:
                        if (TryParseDoubles(operands, 4, out var vp))
                        {
                            var mid = TransformToTopLeft(vp[0], vp[1]);
                            var endPt = TransformToTopLeft(vp[2], vp[3]);
                            currentSegments.Add((curX, curY, mid.TopX, mid.TopY));
                            currentSegments.Add((mid.TopX, mid.TopY, endPt.TopX, endPt.TopY));
                            curX = endPt.TopX;
                            curY = endPt.TopY;
                        }
                        break;
                    case "h":
                        if (hasCurrentPoint)
                        {
                            currentSegments.Add((curX, curY, startX, startY));
                            curX = startX;
                            curY = startY;
                        }
                        break;
                    case "S" or "s":
                        FlushPath(isFilled: false);
                        break;
                    case "f" or "F" or "f*" or "B" or "b" or "B*" or "b*":
                        FlushPath(isFilled: true);
                        break;
                    case "n":
                        pendingRects.Clear();
                        currentSegments.Clear();
                        hasCurrentPoint = false;
                        break;
                    case "Do" when operands.Count >= 1:
                        string resName = operands[^1];
                        if (resources.Forms.TryGetValue(resName, out var formObj))
                        {
                            if (formObj.StreamOffset >= 0 && formObj.StreamLength > 0)
                            {
                                var formBytes = PdfObjectScanner.DecodeStreamPayload(
                                    formObj.DictionaryText,
                                    new ReadOnlySpan<byte>(pdfBytes, formObj.StreamOffset, formObj.StreamLength));
                                var formCtm = MultiplyMatrix(formObj.Matrix, ctm);
                                var childRes = PdfToUnicodeDecoder.MergeFormResources(pdfBytes, formObj.DictionaryText, resources, objects);
                                ParseContentStreamRecursive(
                                    pdfBytes,
                                    objects,
                                    formBytes,
                                    mbLeft,
                                    mbBottom,
                                    unrotW,
                                    unrotH,
                                    rotationDegrees,
                                    childRes,
                                    formCtm,
                                    depth + 1,
                                    placements,
                                    vectors,
                                    textSpans);
                            }
                        }
                        else if (resources.ImageNames.Contains(resName))
                        {
                            var corners = new[]
                            {
                                TransformPoint(0, 0),
                                TransformPoint(1, 0),
                                TransformPoint(0, 1),
                                TransformPoint(1, 1)
                            };
                            var imBox = ToTopLeftBox(
                                corners.Min(c => c.X),
                                corners.Min(c => c.Y),
                                corners.Max(c => c.X),
                                corners.Max(c => c.Y));
                            placements.Add(new ParsedImagePlacement(imBox));
                        }
                        break;
                    case "BT":
                        inText = true;
                        textLineMatrix = [1, 0, 0, 1, 0, 0];
                        textMatrix = [1, 0, 0, 1, 0, 0];
                        break;
                    case "ET":
                        inText = false;
                        break;
                    case "TL" when operands.Count >= 1:
                        if (TryParseDouble(operands[^1], out double tlVal))
                            textLeading = tlVal;
                        break;
                    case "Tc" when operands.Count >= 1:
                        if (TryParseDouble(operands[^1], out double tcVal))
                            charSpacing = tcVal;
                        break;
                    case "Tw" when operands.Count >= 1:
                        if (TryParseDouble(operands[^1], out double twVal))
                            wordSpacing = twVal;
                        break;
                    case "Tz" when operands.Count >= 1:
                        if (TryParseDouble(operands[^1], out double tzVal) && tzVal > 0)
                            horizScale = tzVal / 100.0;
                        break;
                    case "Tf" when operands.Count >= 2:
                        activeFontName = operands[^2];
                        if (TryParseDouble(operands[^1], out double fs) && fs > 0)
                            fontSize = fs;
                        break;
                    case "Td" when inText && operands.Count >= 2:
                        if (TryParseDoubles(operands, 2, out var td))
                        {
                            textLineMatrix = MultiplyMatrix([1, 0, 0, 1, td[0], td[1]], textLineMatrix);
                            textMatrix = [.. textLineMatrix];
                        }
                        break;
                    case "TD" when inText && operands.Count >= 2:
                        if (TryParseDoubles(operands, 2, out var tdd))
                        {
                            textLeading = -tdd[1];
                            textLineMatrix = MultiplyMatrix([1, 0, 0, 1, tdd[0], tdd[1]], textLineMatrix);
                            textMatrix = [.. textLineMatrix];
                        }
                        break;
                    case "T*" when inText:
                        textLineMatrix = MultiplyMatrix([1, 0, 0, 1, 0, -textLeading], textLineMatrix);
                        textMatrix = [.. textLineMatrix];
                        break;
                    case "Tm" when inText && operands.Count >= 6:
                        if (TryParseDoubles(operands, 6, out var tm))
                        {
                            textLineMatrix = tm;
                            textMatrix = [.. tm];
                        }
                        break;
                    case "Tj" or "'" or "\"" or "TJ" when inText && operands.Count >= 1:
                        if (tok == "\"" && operands.Count >= 3)
                        {
                            if (TryParseDouble(operands[^3], out double awVal)) wordSpacing = awVal;
                            if (TryParseDouble(operands[^2], out double acVal)) charSpacing = acVal;
                        }
                        if (tok is "'" or "\"")
                        {
                            textLineMatrix = MultiplyMatrix([1, 0, 0, 1, 0, -textLeading], textLineMatrix);
                            textMatrix = [.. textLineMatrix];
                        }
                        ParsedFontInfo? fontInfo = null;
                        resources.Fonts?.TryGetValue(activeFontName ?? string.Empty, out fontInfo);
                        resources.ToUnicodeFonts.TryGetValue(activeFontName ?? string.Empty, out var cmap);
                        cmap ??= fontInfo?.ToUnicode;
                        var (txt, adv) = tok == "TJ"
                            ? PdfToUnicodeDecoder.DecodeTjArrayWithAdvance(operands[^1], fontInfo, cmap, fontSize, charSpacing, wordSpacing, horizScale)
                            : PdfToUnicodeDecoder.DecodeTextOperandWithAdvance(operands[^1], fontInfo, cmap, fontSize, charSpacing, wordSpacing, horizScale);
                        if (txt.Length > 0)
                        {
                            if (adv <= 0) adv = txt.Length * fontSize * 0.50 * horizScale;
                            if (!string.IsNullOrWhiteSpace(txt))
                            {
                                (double TopX, double TopY) TransformTextPointToTopLeft(double tx, double ty)
                                {
                                    double ux = textMatrix[0] * tx + textMatrix[2] * ty + textMatrix[4];
                                    double uy = textMatrix[1] * tx + textMatrix[3] * ty + textMatrix[5];
                                    return TransformToTopLeft(ux, uy);
                                }

                                var c1 = TransformTextPointToTopLeft(0, -0.25 * fontSize);
                                var c2 = TransformTextPointToTopLeft(adv, -0.25 * fontSize);
                                var c3 = TransformTextPointToTopLeft(adv, 0.90 * fontSize);
                                var c4 = TransformTextPointToTopLeft(0, 0.90 * fontSize);

                                double left = Math.Max(0, Math.Min(Math.Min(c1.TopX, c2.TopX), Math.Min(c3.TopX, c4.TopX)));
                                double top = Math.Max(0, Math.Min(Math.Min(c1.TopY, c2.TopY), Math.Min(c3.TopY, c4.TopY)));
                                double right = Math.Max(left + 0.5, Math.Max(Math.Max(c1.TopX, c2.TopX), Math.Max(c3.TopX, c4.TopX)));
                                double bottom = Math.Max(top + 0.5, Math.Max(Math.Max(c1.TopY, c2.TopY), Math.Max(c3.TopY, c4.TopY)));

                                var basePt = TransformTextPointToTopLeft(0, 0);
                                var ascPt = TransformTextPointToTopLeft(0, fontSize);
                                double effFont = Math.Max(4.0, double.Hypot(ascPt.TopX - basePt.TopX, ascPt.TopY - basePt.TopY));
                                var quad = new PdfQuad(
                                    new PdfPoint(Math.Round(Math.Max(0, c1.TopX), 2), Math.Round(Math.Max(0, c1.TopY), 2)),
                                    new PdfPoint(Math.Round(Math.Max(0, c2.TopX), 2), Math.Round(Math.Max(0, c2.TopY), 2)),
                                    new PdfPoint(Math.Round(Math.Max(0, c3.TopX), 2), Math.Round(Math.Max(0, c3.TopY), 2)),
                                    new PdfPoint(Math.Round(Math.Max(0, c4.TopX), 2), Math.Round(Math.Max(0, c4.TopY), 2)));

                                textSpans.Add(new ParsedTextSpan(
                                    left,
                                    top,
                                    right - left,
                                    effFont,
                                    txt,
                                    bottom - top,
                                    quad,
                                    fontInfo?.BaseFont ?? activeFontName,
                                    fontInfo?.IsBold ?? false,
                                    fontInfo?.IsItalic ?? false));
                            }

                            textMatrix[4] += textMatrix[0] * adv;
                            textMatrix[5] += textMatrix[1] * adv;
                        }
                        break;
                }

                operands.Clear();
            }
            else
            {
                operands.Add(tok);
            }
        }
    }

    private static List<string> TokenizePdfContentStream(string content)
    {
        var tokens = new List<string>(Math.Max(64, content.Length / 8));
        var sb = new StringBuilder(128);
        int i = 0;

        while (i < content.Length)
        {
            char c = content[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '%')
            {
                while (i < content.Length && content[i] != '\n' && content[i] != '\r')
                    i++;
                continue;
            }

            if (c == '(')
            {
                sb.Clear();
                PdfObjectScanner.ReadBalancedParenLiteral(content, ref i, sb);
                tokens.Add(sb.ToString());
                continue;
            }

            if (c == '[')
            {
                sb.Clear();
                sb.Append('[');
                int depth = 1;
                i++;
                while (i < content.Length && depth > 0)
                {
                    char ch = content[i];
                    if (ch == '(')
                    {
                        PdfObjectScanner.ReadBalancedParenLiteral(content, ref i, sb);
                    }
                    else
                    {
                        i++;
                        if (ch == '[') depth++;
                        else if (ch == ']') depth--;
                        sb.Append(ch);
                    }
                }
                tokens.Add(sb.ToString());
                continue;
            }

            if (c == '<')
            {
                if (i + 1 < content.Length && content[i + 1] == '<')
                {
                    int start = i;
                    int depth = 0;
                    while (i < content.Length)
                    {
                        if (i + 1 < content.Length && content[i] == '<' && content[i + 1] == '<')
                        {
                            depth++;
                            i += 2;
                        }
                        else if (i + 1 < content.Length && content[i] == '>' && content[i + 1] == '>')
                        {
                            depth--;
                            i += 2;
                            if (depth <= 0) break;
                        }
                        else
                        {
                            i++;
                        }
                    }
                    tokens.Add(content[start..i]);
                    continue;
                }

                int end = content.IndexOf('>', i + 1);
                if (end < 0)
                {
                    tokens.Add(content[i..]);
                    break;
                }
                tokens.Add(content[i..(end + 1)]);
                i = end + 1;
                continue;
            }

            // Safely consume stray closing delimiters so tokenizer NEVER stalls
            if (c is ')' or ']' or '>')
            {
                i++;
                continue;
            }

            if (c == '/')
            {
                int start = i++;
                while (i < content.Length && !char.IsWhiteSpace(content[i]) && content[i] is not ('/' or '(' or ')' or '[' or ']' or '<' or '>' or '%'))
                    i++;
                tokens.Add(content[start..i]);
                continue;
            }

            int tokStart = i;
            while (i < content.Length && !char.IsWhiteSpace(content[i]) && content[i] is not ('(' or ')' or '[' or ']' or '<' or '>' or '/' or '%'))
                i++;
            if (i > tokStart)
            {
                string ident = content[tokStart..i];
                if (ident == "ID")
                {
                    int biIdx = tokens.LastIndexOf("BI");
                    if (biIdx >= 0 && tokens.Count - biIdx <= 40)
                    {
                        if (i < content.Length && char.IsWhiteSpace(content[i])) i++;
                        int eiPos = FindInlineImageEnd(content, i);
                        i = eiPos >= 0 ? eiPos + 2 : content.Length;
                        tokens.RemoveRange(biIdx, tokens.Count - biIdx);
                        continue;
                    }
                }
                tokens.Add(ident);
            }
            else
                i++;
        }

        return tokens;
    }

    private static int FindInlineImageEnd(string content, int start)
    {
        for (int p = start; p + 1 < content.Length; p++)
        {
            if (content[p] == 'E' && content[p + 1] == 'I' &&
                (p == start || char.IsWhiteSpace(content[p - 1])) &&
                (p + 2 >= content.Length || char.IsWhiteSpace(content[p + 2]) ||
                 content[p + 2] is '/' or '(' or '[' or '<' or '%'))
            {
                return p;
            }
        }
        return -1;
    }

    private static bool IsPdfOperator(string tok) => tok is
        "q" or "Q" or "cm" or "w" or "J" or "j" or "M" or "d" or "ri" or "i" or "gs" or
        "RG" or "rg" or "G" or "g" or "K" or "k" or "CS" or "cs" or "SC" or "sc" or "SCN" or "scn" or
        "re" or "m" or "l" or "c" or "v" or "y" or "h" or
        "S" or "s" or "f" or "F" or "f*" or "B" or "b" or "B*" or "b*" or "n" or "W" or "W*" or
        "Do" or "BT" or "ET" or "Tf" or "Td" or "TD" or "Tm" or "T*" or "Tc" or "Tw" or "Tz" or "TL" or "Tr" or "Ts" or
        "Tj" or "TJ" or "'" or "\"" or "BMC" or "BDC" or "EMC" or "MP" or "DP" or "sh";

    private static double[] MultiplyMatrix(double[] a, double[] b) =>
    [
        a[0] * b[0] + a[1] * b[2],
        a[0] * b[1] + a[1] * b[3],
        a[2] * b[0] + a[3] * b[2],
        a[2] * b[1] + a[3] * b[3],
        a[4] * b[0] + a[5] * b[2] + b[4],
        a[4] * b[1] + a[5] * b[3] + b[5]
    ];

    internal static string UnescapePdfString(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                char next = raw[++i];
                if (next is '\r' or '\n')
                {
                    if (next == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n')
                        i++;
                    continue;
                }

                if (next is >= '0' and <= '7')
                {
                    int octal = next - '0';
                    for (int k = 0; k < 2 && i + 1 < raw.Length && raw[i + 1] is >= '0' and <= '7'; k++)
                        octal = (octal * 8) + (raw[++i] - '0');
                    sb.Append((char)(octal & 0xFF));
                    continue;
                }

                sb.Append(next switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    'b' => '\b',
                    'f' => '\f',
                    '(' => '(',
                    ')' => ')',
                    '\\' => '\\',
                    _ => next
                });
            }
            else
            {
                sb.Append(raw[i]);
            }
        }
        return sb.ToString();
    }

    private static bool TryParseDoubles(List<string> operands, int count, out double[] values)
    {
        values = new double[count];
        int start = operands.Count - count;
        if (start < 0) return false;
        for (int i = 0; i < count; i++)
        {
            if (!TryParseDouble(operands[start + i], out values[i]))
                return false;
        }
        return true;
    }

    private static bool TryParseDouble(string raw, out double val) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out val);
}
