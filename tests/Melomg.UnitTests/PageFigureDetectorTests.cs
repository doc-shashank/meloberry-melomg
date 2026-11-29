using Melomg.Application.Abstractions;
using Melomg.Domain.Documents;
using Melomg.Infrastructure;
using Melomg.Infrastructure.Onnx;
using Melomg.Infrastructure.Pdf;
using Xunit;

namespace Melomg.UnitTests;

public sealed class PageFigureDetectorTests
{
    [Fact]
    public void DetectFiguresOnPage_HonorsConfiguredIouThresholdBelow045_DuringNms()
    {
        var onnx = new OnnxProtobufEngine(new MelomgStorageOptions());
        var scene = new ParsedPageScene(
            new PdfPageInfo(1, 600, 800, 0),
            ImagePlacements: [],
            VectorShapes: [],
            TextSpans: []);

        // Two 240x320 boxes on a 600x800 page:
        // Box A: [60..300, 80..400], Box B: [150..390, 160..480]
        // Intersection = 150x240 = 36,000; Union = 117,600 => IoU = 0.3061 (containment = 0.4688 < 0.72)
        var neuralLayout = new NeuralLayoutOutput(
            [
                new NeuralFigureBox(new BoundingBox(0.10, 0.10, 0.40, 0.40), 0.95, FigureCategory.Figure, "figure"),
                new NeuralFigureBox(new BoundingBox(0.25, 0.20, 0.40, 0.40), 0.85, FigureCategory.Figure, "figure")
            ],
            CaptionNormalizedBoxes: []);

        var strictNms = PageFigureDetector.DetectFiguresOnPage(
            onnx,
            scene,
            mergedTextSpans: [],
            pageBitmap: null,
            confidenceThreshold: 0.35,
            iouThreshold: 0.20,
            neuralLayout: neuralLayout);

        Assert.Single(strictNms);
        Assert.Equal(0.95, strictNms[0].Confidence, precision: 2);

        var relaxedNms = PageFigureDetector.DetectFiguresOnPage(
            onnx,
            scene,
            mergedTextSpans: [],
            pageBitmap: null,
            confidenceThreshold: 0.35,
            iouThreshold: 0.45,
            neuralLayout: neuralLayout);

        Assert.Equal(2, relaxedNms.Count);
    }

    [Fact]
    public void AbsorbContainedSubFigures_PreservesCaptionedInnerFigureInsideUncaptionedOuterFrame()
    {
        var uncaptionedOuterFrame = new DetectedFigureCandidate(
            PageNumber: 4,
            Category: FigureCategory.Diagram,
            BoundingBox: new BoundingBox(50, 50, 300, 300),
            Confidence: 0.90,
            Caption: null,
            Label: "Diagram p4.1",
            Source: DetectionSource.Hybrid);

        var captionedInnerFigure = new DetectedFigureCandidate(
            PageNumber: 4,
            Category: FigureCategory.Figure,
            BoundingBox: new BoundingBox(80, 80, 140, 140),
            Confidence: 0.88,
            Caption: "Fig. 4.2 Detailed cellular pathway.",
            Label: "Fig. 4.2",
            Source: DetectionSource.Hybrid,
            VocabPrefix: "Fig.",
            FigureNumber: "4.2");

        var uncaptionedInnerSubPanel = new DetectedFigureCandidate(
            PageNumber: 4,
            Category: FigureCategory.Figure,
            BoundingBox: new BoundingBox(230, 80, 90, 90),
            Confidence: 0.93,
            Caption: null,
            Label: "Figure p4.3",
            Source: DetectionSource.PageLayout);

        var kept = PageFigureDetector.AbsorbContainedSubFigures(
            [uncaptionedOuterFrame, captionedInnerFigure, uncaptionedInnerSubPanel],
            pageWidthPts: 612);

        Assert.Equal(2, kept.Count);
        Assert.Contains(kept, c => c.Label == "Diagram p4.1");
        Assert.Contains(kept, c => c.Label == "Fig. 4.2");
        Assert.DoesNotContain(kept, c => c.Label == "Figure p4.3");
    }
}
