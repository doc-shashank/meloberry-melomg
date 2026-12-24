using Melomg.Application.Kernel;
using Melomg.Domain.Documents;
using Melomg.Infrastructure.PdfAnalysis;
using Xunit;

namespace Melomg.UnitTests;

public sealed class VisualAndCaptionRefinerTests
{
    [Fact]
    public void SnapBoxEdgesToVisualInk_ReturnsOriginalBox_WhenBitmapHasZeroDimensionsOrShortBuffer()
    {
        var box = new BoundingBox(40, 60, 180, 140);
        var caption = new BoundingBox(40, 205, 180, 16);

        var zeroWidth = new RenderedRgbBitmap(0, 100, 72, new byte[300], "test");
        var zeroHeight = new RenderedRgbBitmap(100, 0, 72, new byte[300], "test");
        var shortBuffer = new RenderedRgbBitmap(100, 100, 72, new byte[10], "test");

        Assert.Equal(box, VisualBoxRefiner.SnapBoxEdgesToVisualInk(box, zeroWidth, caption, 612, 792));
        Assert.Equal(box, VisualBoxRefiner.SnapBoxEdgesToVisualInk(box, zeroHeight, caption, 612, 792));
        Assert.Equal(box, VisualBoxRefiner.SnapBoxEdgesToVisualInk(box, shortBuffer, caption, 612, 792));
    }

    [Fact]
    public void ExpandBoxWithAttachedLabels_RespectsTopAndBottomCaptionBarriers_WithoutHorizontalBleed()
    {
        // Artwork box [100..220, 120..220] with a top caption at y=[104..118] and bottom caption at y=[222..236]
        var artwork = new BoundingBox(100, 120, 120, 100);
        var topCaption = new BoundingBox(100, 104, 120, 14);
        var bottomCaption = new BoundingBox(100, 222, 120, 14);

        var topSpans = new List<ParsedTextSpan>
        {
            // Valid interior/adjacent diagram callout label within artwork Y-band -> should expand right edge to 233
            new(195, 150, 38, 8, "Mitosis", 10),
            // Non-caption fragment sitting inside the top caption band extending left -> must NOT expand left or top
            new(86, 106, 20, 8, "(A)", 10)
        };

        var expandedWithTop = VisualBoxRefiner.ExpandBoxWithAttachedLabels(artwork, topSpans, topCaption, 612, 792);
        Assert.Equal(100.0, expandedWithTop.X, precision: 2);
        Assert.Equal(120.0, expandedWithTop.Y, precision: 2);
        Assert.Equal(233.0, expandedWithTop.Right, precision: 2);

        var bottomSpans = new List<ParsedTextSpan>
        {
            new(195, 150, 38, 8, "Mitosis", 10),
            // Non-caption fragment sitting inside the bottom caption band extending right -> must NOT expand right (233 -> 240) or bottom (220 -> 234)
            new(210, 224, 30, 8, "(B)", 10)
        };

        var expandedWithBottom = VisualBoxRefiner.ExpandBoxWithAttachedLabels(artwork, bottomSpans, bottomCaption, 612, 792);
        Assert.Equal(100.0, expandedWithBottom.X, precision: 2);
        Assert.Equal(220.0, expandedWithBottom.Bottom, precision: 2);
        Assert.Equal(233.0, expandedWithBottom.Right, precision: 2);
    }

    [Fact]
    public void TrimRunningHeaderAndFooter_SeparatesBottomFooterAcrossWideWhitespaceGap()
    {
        const int pageW = 612;
        const int pageH = 792;
        var rgb = new byte[pageW * pageH * 3];
        Array.Fill(rgb, (byte)255);

        void PaintBand(int y0, int y1, int x0, int x1, byte val)
        {
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int idx = (y * pageW + x) * 3;
                    rgb[idx] = val;
                    rgb[idx + 1] = val;
                    rgb[idx + 2] = val;
                }
            }
        }

        // Figure ink at y=500..700, wide clean whitespace gap y=701..759 (extends past yEnd = pageH - 72 = 720),
        // and running footer ink at y=760..774
        PaintBand(500, 700, 60, 540, 85);
        PaintBand(760, 774, 60, 540, 40);

        var bmp = new RenderedRgbBitmap(pageW, pageH, 72, rgb, "test");
        var spans = new List<ParsedTextSpan>
        {
            new(60, 760, 180, 9, "Robbins Basic Pathology • 760", 11)
        };

        var noisyBox = new BoundingBox(58, 498, 484, 294);
        var trimmed = VisualBoxRefiner.TrimRunningHeaderAndFooter(noisyBox, bmp, spans, pageW, pageH);

        Assert.Equal(noisyBox.Y, trimmed.Y, precision: 2);
        Assert.InRange(trimmed.Bottom, 700.0, 722.0);
    }

    [Fact]
    public void TryScoreCaptionMatch_RejectsHorizontallyOverlappingSideCaptions_AndReusesPrecomputedAnchors()
    {
        // Figure box [60..260, 100..240]
        var figBox = new BoundingBox(60, 100, 200, 140);
        // Overlapping caption vertically in the middle of the box (not above/below, and horizontally overlapping X=[150..310])
        var overlappingAnchor = new PageCaptionAnchor(
            "Fig. 3.1 Overlapping text",
            new BoundingBox(150, 150, 160, 20),
            new ParsedFigureCaption("Fig.", "3.1", "Fig. 3.1", "Overlapping text"));

        Assert.False(CaptionAnchorMatcher.TryScoreCaptionMatch(figBox, overlappingAnchor, "Fig.", out _));

        // Disjoint side-column caption strictly to the right (X=275 >= figBox.Right=260) should match
        var disjointSideAnchor = new PageCaptionAnchor(
            "Fig. 3.2 Adjacent column caption",
            new BoundingBox(275, 150, 160, 20),
            new ParsedFigureCaption("Fig.", "3.2", "Fig. 3.2", "Adjacent column caption"));

        Assert.True(CaptionAnchorMatcher.TryScoreCaptionMatch(figBox, disjointSideAnchor, "Fig.", out double sideScore));
        Assert.Equal(31.0, sideScore, precision: 2); // horizGap (15) + 22 - 6 (dominant prefix bonus)

        // Precomputed anchors passed to AssignCaptionsToPageFigures should be used directly even if textSpans is empty
        var regions = new List<(BoundingBox Box, double Confidence, FigureCategory Category, DetectionSource Source)>
        {
            (figBox, 0.92, FigureCategory.Figure, DetectionSource.Hybrid)
        };
        var assigned = CaptionAnchorMatcher.AssignCaptionsToPageFigures(
            regions,
            textSpans: [],
            pageW: 612,
            pageH: 792,
            dominantVocabPrefix: "Fig.",
            precomputedAnchors: [disjointSideAnchor]);

        var single = Assert.Single(assigned);
        Assert.Equal("3.2", single.Anchor?.Parsed.Number);
    }
}
