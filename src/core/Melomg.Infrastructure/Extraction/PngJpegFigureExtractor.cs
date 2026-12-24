using System.Text.Json;
using Melomg.Application.Extraction;
using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Kernel;
using Melomg.Infrastructure.Documents;
using Melomg.Infrastructure.Extraction.Encoders;

namespace Melomg.Infrastructure.Extraction;

public sealed class PngJpegFigureExtractor(
    IPdfPageRenderer pageRenderer,
    IFigureLabelDetector labelDetector,
    IFigureContourSegmenter? contourSegmenter = null,
    IBitmapTextBoxDetector? bitmapTextDetector = null,
    IPdfTableExtractor? tableExtractor = null,
    IPdfVectorExporter? vectorExporter = null,
    ISubPanelDetector? subPanelDetector = null) : IFigureImageExtractor, IPageSnapshotExporter
{
    public async Task<Result<ExtractedFigureArtifact>> ExtractFigureAsync(
        PdfDocument document,
        DocumentFigure figure,
        ExtractionOptions options,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        var batchRes = await ExtractFiguresAsync(document, [figure], options, outputDirectory, onProgress: null, cancellationToken);
        if (!batchRes.IsSuccess)
            return batchRes.Error!;

        return batchRes.Value[0];
    }

    public async Task<Result<IReadOnlyList<ExtractedFigureArtifact>>> ExtractFiguresAsync(
        PdfDocument document,
        IReadOnlyList<DocumentFigure> figures,
        ExtractionOptions options,
        string outputDirectory,
        Action<string, string, int?, int?, int?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (figures.Count == 0)
            return FigureErrors.NoFiguresMatch("empty selection");

        if (!File.Exists(document.StoredPdfPath))
            return DocumentErrors.PdfFileNotFound(document.StoredPdfPath);

        var sessionRes = await pageRenderer.OpenSessionAsync(document.StoredPdfPath, cancellationToken);
        if (!sessionRes.IsSuccess)
            return sessionRes.Error!;

        await using var session = sessionRes.Value;
        Directory.CreateDirectory(outputDirectory);

        var results = new List<ExtractedFigureArtifact>(figures.Count);
        var usedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var figure in figures)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var page = document.GetPage(figure.PageNumber);
            if (page is null)
                return DocumentErrors.InvalidPageNumber(figure.PageNumber, document.PageCount);

            var effectiveBox = figure.GetEffectiveCropBox(options.IncludeCaption, page);
            string baseStem = ResolveUniqueFileStem(figure, usedFileNames);

            bool isTable = figure.Category == FigureCategory.Table;
            bool emitTableMarkdown = isTable && options.TableFormat is TableOutputFormat.Markdown or TableOutputFormat.Both;
            bool emitImage = !isTable || options.TableFormat is TableOutputFormat.Image or TableOutputFormat.Both;

            string? markdownPath = null;
            long markdownBytes = 0;
            if (emitTableMarkdown && tableExtractor is not null)
            {
                var tblRes = await tableExtractor.ExtractTableAsync(
                    document.StoredPdfPath,
                    figure.PageNumber,
                    figure.BoundingBox,
                    figure.Id,
                    figure.Caption,
                    figure.FigureNumber,
                    cancellationToken);
                if (!tblRes.IsSuccess)
                    return tblRes.Error!;

                string tableMd = tblRes.Value.ToMarkdown(includeCaption: true);
                markdownPath = Path.Combine(outputDirectory, $"{baseStem}.md");
                await File.WriteAllTextAsync(markdownPath, tableMd, cancellationToken);
                markdownBytes = new FileInfo(markdownPath).Length;
            }

            string? vectorSvgPath = null;
            if (options.PreserveVectors && vectorExporter is not null)
            {
                var svgRes = await vectorExporter.TryExportRegionSvgAsync(
                    document.StoredPdfPath,
                    figure.PageNumber,
                    effectiveBox,
                    cancellationToken);
                if (svgRes.IsSuccess && !string.IsNullOrWhiteSpace(svgRes.Value))
                {
                    vectorSvgPath = Path.Combine(outputDirectory, $"{baseStem}.svg");
                    await File.WriteAllTextAsync(vectorSvgPath, svgRes.Value, cancellationToken);
                }
            }

            if (!emitImage)
            {
                results.Add(new ExtractedFigureArtifact(
                    figure.Id,
                    figure.Index,
                    figure.PageNumber,
                    OutputImagePath: string.Empty,
                    MetadataJsonPath: null,
                    Format: "markdown",
                    Dpi: options.Dpi,
                    PaddingPx: options.PaddingPx,
                    PixelWidth: 0,
                    PixelHeight: 0,
                    FileSizeBytes: markdownBytes,
                    IncludedCaption: options.IncludeCaption && figure.CaptionBoundingBox is not null,
                    RenderEngine: session.RenderEngine,
                    AppliedMasks: [],
                    Quality: options.Quality,
                    FigureNumber: figure.FigureNumber,
                    Label: figure.Label,
                    Caption: figure.Caption,
                    Confidence: figure.Confidence,
                    Category: figure.Category.ToString().ToLowerInvariant(),
                    OutputMarkdownPath: markdownPath,
                    VectorSvgPath: vectorSvgPath));

                int mdDoneCount = results.Count;
                int mdPct = figures.Count > 0 ? Math.Clamp((int)Math.Round(15 + (mdDoneCount / (double)figures.Count) * 80.0), 15, 95) : 95;
                onProgress?.Invoke("extract", $"Extracted {mdDoneCount}/{figures.Count} item(s)...", mdDoneCount, figures.Count, mdPct);
                continue;
            }

            var renderBox = ComputeClampedRenderBox(
                effectiveBox,
                figure.CaptionBoundingBox,
                options.IncludeCaption,
                page,
                options.Dpi,
                options.PaddingPx);

            var renderRes = await session.RenderRegionAsync(
                figure.PageNumber,
                page,
                renderBox,
                options.Dpi,
                paddingPx: 0,
                cancellationToken);

            if (!renderRes.IsSuccess)
                return renderRes.Error!;

            var bitmap = renderRes.Value;
            var (cropLeftPts, cropTopPts, cropWidthPts, cropHeightPts) =
                RgbCanvasPrimitives.ComputeCroppedBoundsPts(renderBox, page, options.Dpi, 0);

            if (options.TightBounds && bitmap.Width > 4 && bitmap.Height > 4)
            {
                var (tx, ty, tw, th) = PixelContourExtractor.ComputeTightPixelBounds(bitmap.RgbPixels, bitmap.Width, bitmap.Height);
                int pad = Math.Clamp(options.PaddingPx, 0, 100);
                int cx0 = Math.Max(0, tx - pad);
                int cy0 = Math.Max(0, ty - pad);
                int cx1 = Math.Min(bitmap.Width, tx + tw + pad);
                int cy1 = Math.Min(bitmap.Height, ty + th + pad);
                int cw = Math.Max(1, cx1 - cx0);
                int ch = Math.Max(1, cy1 - cy0);
                if (cw < bitmap.Width || ch < bitmap.Height)
                {
                    double ptPerPxX = cropWidthPts / Math.Max(1, bitmap.Width);
                    double ptPerPxY = cropHeightPts / Math.Max(1, bitmap.Height);
                    cropLeftPts += cx0 * ptPerPxX;
                    cropTopPts += cy0 * ptPerPxY;
                    cropWidthPts = cw * ptPerPxX;
                    cropHeightPts = ch * ptPerPxY;
                    var croppedRgb = PixelContourExtractor.CropRgb(bitmap.RgbPixels, bitmap.Width, bitmap.Height, cx0, cy0, cw, ch);
                    bitmap = new RenderedRgbBitmap(cw, ch, bitmap.Dpi, croppedRgb, bitmap.RenderEngine);
                }
            }

            PixelRect? exactPixelBounds = null;
            IReadOnlyList<PdfPoint>? contourPx = null;
            IReadOnlyList<PdfPoint>? contourNorm = null;
            if (options.ExtractContour || options.TightBounds)
            {
                var (ex, ey, ew, eh) = PixelContourExtractor.ComputeTightPixelBounds(bitmap.RgbPixels, bitmap.Width, bitmap.Height);
                exactPixelBounds = new PixelRect(ex, ey, ew, eh, bitmap.Width, bitmap.Height);
            }
            if (options.ExtractContour)
            {
                contourPx = contourSegmenter is not null
                    ? await contourSegmenter.TrySegmentFigureContourAsync(bitmap, cancellationToken)
                    : null;
                if (contourPx is not { Count: >= 3 })
                {
                    var bg = PixelContourExtractor.EstimateBorderBackground(bitmap.RgbPixels, bitmap.Width, bitmap.Height);
                    var fgMask = PixelContourExtractor.ExtractForegroundMask(bitmap.RgbPixels, bitmap.Width, bitmap.Height, bg);
                    contourPx = PixelContourExtractor.TraceOuterContour(fgMask, bitmap.Width, bitmap.Height);
                }
                if (contourPx is { Count: >= 3 })
                {
                    contourNorm = contourPx
                        .Select(p => new PdfPoint(
                            Math.Round(Math.Clamp(p.X / Math.Max(1, bitmap.Width), 0.0, 1.0), 6),
                            Math.Round(Math.Clamp(p.Y / Math.Max(1, bitmap.Height), 0.0, 1.0), 6)))
                        .ToList();
                }
                else
                {
                    contourPx = null;
                }
            }

            double pxScaleX = bitmap.Width / Math.Max(0.5, cropWidthPts);
            double pxScaleY = bitmap.Height / Math.Max(0.5, cropHeightPts);

            var masksToApply = await ResolveMasksToApplyAsync(
                document.StoredPdfPath,
                figure,
                effectiveBox,
                bitmap,
                new BoundingBox(cropLeftPts, cropTopPts, cropWidthPts, cropHeightPts),
                options,
                cancellationToken);

            var appliedInfos = new List<AppliedMaskInfo>(masksToApply.Count);
            int maskSeq = 1;
            int maskPad = Math.Clamp(options.MaskPaddingPx, 0, 20);
            double cropRightPts = cropLeftPts + cropWidthPts;
            double cropBottomPts = cropTopPts + cropHeightPts;
            foreach (var mask in masksToApply)
            {
                if (mask.Box.Right <= cropLeftPts ||
                    mask.Box.X >= cropRightPts ||
                    mask.Box.Bottom <= cropTopPts ||
                    mask.Box.Y >= cropBottomPts)
                {
                    continue;
                }

                int mx = Math.Clamp((int)Math.Floor((mask.Box.X - cropLeftPts) * pxScaleX) - maskPad, 0, Math.Max(0, bitmap.Width - 1));
                int my = Math.Clamp((int)Math.Floor((mask.Box.Y - cropTopPts) * pxScaleY) - maskPad, 0, Math.Max(0, bitmap.Height - 1));
                int mr = Math.Clamp((int)Math.Ceiling((mask.Box.Right - cropLeftPts) * pxScaleX) + maskPad, mx + 1, bitmap.Width);
                int mb = Math.Clamp((int)Math.Ceiling((mask.Box.Bottom - cropTopPts) * pxScaleY) + maskPad, my + 1, bitmap.Height);
                int mw = Math.Max(1, mr - mx);
                int mh = Math.Max(1, mb - my);

                // Opt-in pixel-tight ink snapping (off by default per user config)
                if (options.TightLabelMasks && mask.Polygon is not { Count: >= 3 })
                {
                    (mx, my, mw, mh) = PixelContourExtractor.SnapMaskRectToInk(
                        bitmap.RgbPixels, bitmap.Width, bitmap.Height, mx, my, mw, mh, marginPx: maskPad);
                }

                bool applyToImage = options.MaskMode == MaskOutputMode.Apply;
                List<PdfPoint>? pixelPoly = null;
                List<PdfPoint>? normPoly = null;

                if (mask.Polygon is { Count: >= 3 } polyPts)
                {
                    var pxVerts = new List<(double X, double Y)>(polyPts.Count);
                    pixelPoly = new List<PdfPoint>(polyPts.Count);
                    normPoly = new List<PdfPoint>(polyPts.Count);
                    foreach (var pt in polyPts)
                    {
                        double px = Math.Clamp((pt.X - cropLeftPts) * pxScaleX, 0.0, bitmap.Width);
                        double py = Math.Clamp((pt.Y - cropTopPts) * pxScaleY, 0.0, bitmap.Height);
                        pxVerts.Add((px, py));
                        pixelPoly.Add(new PdfPoint(Math.Round(px, 2), Math.Round(py, 2)));
                        normPoly.Add(new PdfPoint(
                            Math.Round(Math.Clamp(px / Math.Max(1, bitmap.Width), 0.0, 1.0), 6),
                            Math.Round(Math.Clamp(py / Math.Max(1, bitmap.Height), 0.0, 1.0), 6)));
                    }
                    if (applyToImage)
                        ImageObfuscator.ApplyPolygonMask(bitmap.RgbPixels, bitmap.Width, bitmap.Height, pxVerts, mask.Style, mask.ColorHex);
                }
                else if (applyToImage)
                {
                    ImageObfuscator.ApplyMask(bitmap.RgbPixels, bitmap.Width, bitmap.Height, mx, my, mw, mh, mask.Style, mask.ColorHex);
                }

                double nx = Math.Round(Math.Clamp(mx / (double)Math.Max(1, bitmap.Width), 0.0, 1.0), 6);
                double ny = Math.Round(Math.Clamp(my / (double)Math.Max(1, bitmap.Height), 0.0, 1.0), 6);
                double nw = Math.Round(Math.Clamp(mw / (double)Math.Max(1, bitmap.Width), 0.0, 1.0 - nx), 6);
                double nh = Math.Round(Math.Clamp(mh / (double)Math.Max(1, bitmap.Height), 0.0, 1.0 - ny), 6);

                appliedInfos.Add(new AppliedMaskInfo(
                    maskSeq++,
                    mask.Box,
                    mx,
                    my,
                    mw,
                    mh,
                    mask.Text,
                    FigureLabelMask.FormatStyle(mask.Style),
                    mask.Source,
                    nx,
                    ny,
                    nw,
                    nh,
                    applyToImage,
                    pixelPoly,
                    normPoly));
            }

            string ext = options.Format == "jpg" ? "jpg" : "png";
            string imagePath = Path.Combine(outputDirectory, $"{baseStem}.{ext}");
            string? metaPath = null;
            string? coordsPath = null;
            byte[] encodedBytes = EncodeBitmap(bitmap, options.Format, options.Dpi, options.Quality);
            await File.WriteAllBytesAsync(imagePath, encodedBytes, cancellationToken);

            if (options.EmitCoords)
            {
                coordsPath = Path.Combine(outputDirectory, $"{baseStem}.coords.json");
                var coordsDoc = BuildCoordinatesDocument(
                    figure.Id, document.Id, figure.PageNumber,
                    figure.Category.ToString().ToLowerInvariant(),
                    Path.GetFileName(imagePath),
                    bitmap.Width, bitmap.Height, options.Dpi, appliedInfos);
                await File.WriteAllTextAsync(
                    coordsPath,
                    JsonSerializer.Serialize(coordsDoc, ImageCoordinatesJsonContext.Default.ImageCoordinatesDocument),
                    cancellationToken);
            }

            if (options.IncludeMetadata)
            {
                metaPath = Path.Combine(outputDirectory, $"{baseStem}.meta.json");
                var metadata = new FigureSidecarMetadata(
                    figure.Id,
                    document.Id,
                    figure.Index,
                    figure.PageNumber,
                    figure.PageFigureIndex,
                    figure.Category.ToString().ToLowerInvariant(),
                    figure.Confidence,
                    DocumentFigure.FormatSourceTag(figure.Source),
                    bitmap.RenderEngine,
                    figure.Label,
                    figure.VocabPrefix,
                    figure.FigureNumber,
                    figure.Caption,
                    options.IncludeCaption && figure.CaptionBoundingBox is not null,
                    figure.BoundingBox,
                    figure.CaptionBoundingBox,
                    effectiveBox,
                    bitmap.Width,
                    bitmap.Height,
                    options.Dpi,
                    options.Quality,
                    options.PaddingPx,
                    options.Format,
                    appliedInfos,
                    imagePath,
                    TimeProvider.System.GetUtcNow(),
                    exactPixelBounds,
                    contourPx,
                    contourNorm,
                    markdownPath,
                    coordsPath,
                    vectorSvgPath);

                await File.WriteAllTextAsync(
                    metaPath,
                    JsonSerializer.Serialize(metadata, FigureMetadataJsonContext.Default.FigureSidecarMetadata),
                    cancellationToken);
            }

            results.Add(new ExtractedFigureArtifact(
                figure.Id,
                figure.Index,
                figure.PageNumber,
                imagePath,
                metaPath,
                options.Format,
                options.Dpi,
                options.PaddingPx,
                bitmap.Width,
                bitmap.Height,
                encodedBytes.LongLength,
                options.IncludeCaption && figure.CaptionBoundingBox is not null,
                bitmap.RenderEngine,
                appliedInfos,
                options.Quality,
                figure.FigureNumber,
                figure.Label,
                figure.Caption,
                figure.Confidence,
                figure.Category.ToString().ToLowerInvariant(),
                exactPixelBounds,
                contourPx,
                contourNorm,
                markdownPath,
                coordsPath,
                vectorSvgPath));

            // Optional sub-panel splitting (e.g. Fig. 2.1(a), (b))
            if (options.SplitPanels && subPanelDetector is not null && !isTable)
            {
                var panelRes = await subPanelDetector.DetectSubPanelsAsync(
                    document.StoredPdfPath, figure.PageNumber, effectiveBox, bitmap, cancellationToken);
                if (panelRes.IsSuccess && panelRes.Value.Count >= 2)
                {
                    foreach (var panel in panelRes.Value)
                    {
                        var panelArtifact = await ExtractSubPanelAsync(
                            session, document, figure, page, panel, baseStem, usedFileNames, options, outputDirectory, cancellationToken);
                        if (panelArtifact is not null)
                            results.Add(panelArtifact);
                    }
                }
            }

            int doneCount = results.Count;
            int pct = figures.Count > 0 ? Math.Clamp((int)Math.Round(15 + (doneCount / (double)figures.Count) * 80.0), 15, 95) : 95;
            onProgress?.Invoke("extract", $"Extracted {doneCount}/{figures.Count} figure(s)...", doneCount, figures.Count, pct);
        }

        return Result<IReadOnlyList<ExtractedFigureArtifact>>.Success(results);
    }

    public async Task<Result<string>> WriteManifestAsync(
        PdfDocument document,
        IReadOnlyList<ExtractedFigureArtifact> artifacts,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputDirectory);
        string manifestPath = Path.Combine(outputDirectory, "manifest.json");
        string cwd = Directory.GetCurrentDirectory();
        string fullOutDir = Path.GetFullPath(outputDirectory);
        string relOutDir = MakeRelativeForwardPath(cwd, fullOutDir);

        var entries = new Dictionary<string, FigureManifestEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var art in artifacts)
        {
            string baseKey = !string.IsNullOrWhiteSpace(art.FigureNumber)
                ? (!string.IsNullOrWhiteSpace(art.PanelLabel) ? $"{art.FigureNumber}{art.PanelLabel}" : art.FigureNumber!)
                : (!string.IsNullOrWhiteSpace(art.PanelLabel) ? $"{art.FigureId}_{art.PanelLabel}" : art.FigureId);
            string key = baseKey;
            if (entries.ContainsKey(key))
            {
                key = $"{baseKey}_i{art.Index}";
                int suffix = 2;
                while (entries.ContainsKey(key))
                    key = $"{baseKey}_i{art.Index}_{suffix++}";
            }

            string primaryPath = !string.IsNullOrWhiteSpace(art.OutputImagePath)
                ? art.OutputImagePath
                : (art.OutputMarkdownPath ?? string.Empty);
            string fullImgPath = string.IsNullOrWhiteSpace(primaryPath) ? string.Empty : Path.GetFullPath(primaryPath);
            string relImgPath = string.IsNullOrWhiteSpace(fullImgPath) ? string.Empty : MakeRelativeForwardPath(cwd, fullImgPath);
            string fileName = string.IsNullOrWhiteSpace(fullImgPath) ? string.Empty : Path.GetFileName(fullImgPath);
            string? relMdPath = string.IsNullOrWhiteSpace(art.OutputMarkdownPath) ? null : MakeRelativeForwardPath(cwd, Path.GetFullPath(art.OutputMarkdownPath));
            string? relCoordsPath = string.IsNullOrWhiteSpace(art.CoordsJsonPath) ? null : MakeRelativeForwardPath(cwd, Path.GetFullPath(art.CoordsJsonPath));
            string? relSvgPath = string.IsNullOrWhiteSpace(art.VectorSvgPath) ? null : MakeRelativeForwardPath(cwd, Path.GetFullPath(art.VectorSvgPath));
            var fig = document.FindFigure(art.ParentFigureId ?? art.FigureId);

            entries[key] = new FigureManifestEntry(
                art.FigureId,
                art.FigureNumber ?? fig?.FigureNumber,
                art.PageNumber,
                art.Category ?? fig?.Category.ToString().ToLowerInvariant() ?? "figure",
                art.Label ?? fig?.Label,
                art.Caption ?? fig?.Caption,
                art.Confidence > 0 ? art.Confidence : (fig?.Confidence ?? 0),
                relImgPath,
                fileName,
                art.PixelWidth,
                art.PixelHeight,
                relMdPath,
                relCoordsPath,
                relSvgPath,
                art.ParentFigureId,
                art.PanelLabel);
        }

        var manifest = new FigureManifestDocument(
            document.Id,
            TimeProvider.System.GetUtcNow(),
            relOutDir,
            entries);

        string json = JsonSerializer.Serialize(manifest, FigureManifestJsonContext.Default.FigureManifestDocument);
        await File.WriteAllTextAsync(manifestPath, json, cancellationToken);
        return manifestPath;
    }

    private static string MakeRelativeForwardPath(string baseDir, string targetPath)
    {
        try
        {
            string normBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normTarget = Path.GetFullPath(targetPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(normBase, normTarget, StringComparison.OrdinalIgnoreCase))
                return ".";
            string basePrefix = normBase + Path.DirectorySeparatorChar;
            if (normTarget.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(normBase, normTarget).Replace('\\', '/');
        }
        catch
        {
        }
        return targetPath.Replace('\\', '/');
    }

    public async Task<Result<IReadOnlyList<RenderedPageArtifact>>> ExportPagesAsync(
        PdfDocument document,
        IReadOnlyList<int> pageNumbers,
        RenderPageOptions options,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(document.StoredPdfPath))
            return DocumentErrors.PdfFileNotFound(document.StoredPdfPath);

        var sessionRes = await pageRenderer.OpenSessionAsync(document.StoredPdfPath, cancellationToken);
        if (!sessionRes.IsSuccess)
            return sessionRes.Error!;

        await using var session = sessionRes.Value;
        Directory.CreateDirectory(outputDirectory);

        var artifacts = new List<RenderedPageArtifact>(pageNumbers.Count);
        foreach (int pageNum in pageNumbers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var page = document.GetPage(pageNum);
            if (page is null)
                return DocumentErrors.InvalidPageNumber(pageNum, document.PageCount);

            var bmpRes = await session.RenderPageAsync(pageNum, options.Dpi, cancellationToken);
            if (!bmpRes.IsSuccess)
                return bmpRes.Error!;

            var bmp = bmpRes.Value;
            var pageFigs = document.Figures.Where(f => f.PageNumber == pageNum).ToList();
            if (options.Overlay)
                OverlayDrawer.DrawPageOverlay(bmp.RgbPixels, bmp.Width, bmp.Height, page, pageFigs);

            string ext = options.Format == "jpg" ? "jpg" : "png";
            string suffix = options.Overlay ? "_overlay" : "";
            string imagePath = Path.Combine(outputDirectory, $"page_{pageNum:D3}{suffix}.{ext}");
            byte[] encodedBytes = EncodeBitmap(bmp, options.Format, options.Dpi, options.Quality);
            await File.WriteAllBytesAsync(imagePath, encodedBytes, cancellationToken);

            artifacts.Add(new RenderedPageArtifact(
                pageNum,
                imagePath,
                options.Format,
                options.Dpi,
                bmp.Width,
                bmp.Height,
                encodedBytes.LongLength,
                options.Overlay,
                options.Overlay ? pageFigs.Count : 0,
                bmp.RenderEngine,
                options.Quality));
        }

        return Result<IReadOnlyList<RenderedPageArtifact>>.Success(artifacts);
    }

    public async Task<Result> VerifyExtractedImageAsync(
        string imagePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return new Error("Figure.MissingImage", $"Extracted image '{imagePath}' was not found on disk.", ErrorType.NotFound);

        byte[] header = new byte[12];
        await using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        int read = await fs.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        if (read < 8)
            return new Error("Figure.CorruptedImage", $"Extracted image '{imagePath}' is truncated.", ErrorType.Validation);

        bool isPng = header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                     header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A;
        bool isJpeg = header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;

        if (!isPng && !isJpeg)
            return new Error("Figure.CorruptedImage", $"Extracted image '{imagePath}' does not have valid PNG or JPEG magic bytes.", ErrorType.Validation);

        return Result.Success();
    }

    private async Task<List<(BoundingBox Box, string? Text, ObfuscationStyle Style, string? ColorHex, string Source, IReadOnlyList<PdfPoint>? Polygon)>>
        ResolveMasksToApplyAsync(
            string pdfPath,
            DocumentFigure figure,
            BoundingBox effectiveBox,
            RenderedRgbBitmap bitmap,
            BoundingBox cropBoxPts,
            ExtractionOptions options,
            CancellationToken cancellationToken)
    {
        var list = new List<(BoundingBox Box, string? Text, ObfuscationStyle Style, string? ColorHex, string Source, IReadOnlyList<PdfPoint>? Polygon)>();

        if (!options.IgnoreSavedMasks)
        {
            foreach (var saved in figure.LabelMasks)
            {
                if (saved.BoundingBox.Right > effectiveBox.X &&
                    saved.BoundingBox.X < effectiveBox.Right &&
                    saved.BoundingBox.Bottom > effectiveBox.Y &&
                    saved.BoundingBox.Y < effectiveBox.Bottom)
                {
                    list.Add((saved.BoundingBox, saved.LabelText, saved.Style, saved.ColorHex, "saved", saved.Polygon?.Points));
                }
            }
        }

        bool wantAuto = options.ObfuscateAllLabels || (options.ObfuscateLabelPatterns is { Count: > 0 });
        if (!wantAuto)
            return list;

        var labelsRes = await labelDetector.DetectLabelsInRegionAsync(pdfPath, figure.PageNumber, figure.BoundingBox, cancellationToken);
        var detectedLabels = labelsRes.IsSuccess ? labelsRes.Value.ToList() : new List<DetectedTextLabel>();

        // Tier-2 fallback/supplement: if optional bitmap text-det ONNX slot is enabled, detect rasterized diagram labels
        if (bitmapTextDetector is not null)
        {
            var bmpLabels = await bitmapTextDetector.DetectBitmapLabelsAsync(bitmap, cropBoxPts, cancellationToken);
            foreach (var bl in bmpLabels)
            {
                if (!detectedLabels.Any(v => v.BoundingBox.ComputeIoU(bl.BoundingBox) >= 0.45))
                    detectedLabels.Add(bl);
            }
        }

        foreach (var lbl in detectedLabels)
        {
            if (!options.ObfuscateAllLabels &&
                !ExtractionOptions.MatchesAnyPattern(lbl.Text, options.ObfuscateLabelPatterns ?? []))
            {
                continue;
            }

            // Exclude caption block lines from automatic diagram-label redaction
            if (figure.CaptionBoundingBox is { } capBox && lbl.BoundingBox.ComputeContainment(capBox) >= 0.50)
                continue;

            if (list.Any(existing => existing.Box.ComputeIoU(lbl.BoundingBox) >= 0.50))
                continue;

            list.Add((lbl.BoundingBox, lbl.Text, options.ObfuscationStyle, options.ObfuscationColorHex, "auto-label", lbl.Quad));
        }

        return list;
    }

    private async Task<ExtractedFigureArtifact?> ExtractSubPanelAsync(
        IPdfRenderSession session,
        PdfDocument document,
        DocumentFigure parentFigure,
        PdfPageInfo page,
        DetectedSubPanel panel,
        string parentStem,
        HashSet<string> usedFileNames,
        ExtractionOptions options,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        var panelBox = panel.BoundingBoxPts.ClampToPage(page.WidthPts, page.HeightPts);
        var renderRes = await session.RenderRegionAsync(
            parentFigure.PageNumber, page, panelBox, options.Dpi, paddingPx: Math.Min(4, options.PaddingPx), cancellationToken);
        if (!renderRes.IsSuccess)
            return null;

        var bmp = renderRes.Value;
        var (cropLeftPts, cropTopPts, cropWidthPts, cropHeightPts) =
            RgbCanvasPrimitives.ComputeCroppedBoundsPts(panelBox, page, options.Dpi, Math.Min(4, options.PaddingPx));

        if (options.TightBounds && bmp.Width > 4 && bmp.Height > 4)
        {
            var (tx, ty, tw, th) = PixelContourExtractor.ComputeTightPixelBounds(bmp.RgbPixels, bmp.Width, bmp.Height);
            int pad = Math.Clamp(Math.Min(4, options.PaddingPx), 0, 100);
            int cx0 = Math.Max(0, tx - pad);
            int cy0 = Math.Max(0, ty - pad);
            int cx1 = Math.Min(bmp.Width, tx + tw + pad);
            int cy1 = Math.Min(bmp.Height, ty + th + pad);
            int cw = Math.Max(1, cx1 - cx0);
            int ch = Math.Max(1, cy1 - cy0);
            if (cw < bmp.Width || ch < bmp.Height)
            {
                double ptPerPxX = cropWidthPts / Math.Max(1, bmp.Width);
                double ptPerPxY = cropHeightPts / Math.Max(1, bmp.Height);
                cropLeftPts += cx0 * ptPerPxX;
                cropTopPts += cy0 * ptPerPxY;
                cropWidthPts = cw * ptPerPxX;
                cropHeightPts = ch * ptPerPxY;
                bmp = new RenderedRgbBitmap(cw, ch, bmp.Dpi, PixelContourExtractor.CropRgb(bmp.RgbPixels, bmp.Width, bmp.Height, cx0, cy0, cw, ch), bmp.RenderEngine);
            }
        }

        string panelStem = $"{parentStem}_{panel.PanelLabel}";
        int suffix = 2;
        while (!usedFileNames.Add(panelStem))
            panelStem = $"{parentStem}_{panel.PanelLabel}_{suffix++}";

        string ext = options.Format == "jpg" ? "jpg" : "png";
        string imagePath = Path.Combine(outputDirectory, $"{panelStem}.{ext}");
        byte[] encodedBytes = EncodeBitmap(bmp, options.Format, options.Dpi, options.Quality);
        await File.WriteAllBytesAsync(imagePath, encodedBytes, cancellationToken);

        string? svgPath = null;
        if (options.PreserveVectors && vectorExporter is not null)
        {
            var svgRes = await vectorExporter.TryExportRegionSvgAsync(document.StoredPdfPath, parentFigure.PageNumber, panelBox, cancellationToken);
            if (svgRes.IsSuccess && !string.IsNullOrWhiteSpace(svgRes.Value))
            {
                svgPath = Path.Combine(outputDirectory, $"{panelStem}.svg");
                await File.WriteAllTextAsync(svgPath, svgRes.Value, cancellationToken);
            }
        }

        string panelFigId = $"{parentFigure.Id}_{panel.PanelLabel}";
        string? panelNum = !string.IsNullOrWhiteSpace(parentFigure.FigureNumber)
            ? $"{parentFigure.FigureNumber}{panel.PanelLabel}"
            : null;

        return new ExtractedFigureArtifact(
            panelFigId,
            parentFigure.Index,
            parentFigure.PageNumber,
            imagePath,
            MetadataJsonPath: null,
            options.Format,
            options.Dpi,
            Math.Min(4, options.PaddingPx),
            bmp.Width,
            bmp.Height,
            encodedBytes.LongLength,
            IncludedCaption: false,
            bmp.RenderEngine,
            AppliedMasks: [],
            Quality: options.Quality,
            FigureNumber: panelNum,
            Label: $"{parentFigure.Label} ({panel.PanelLabel})",
            Caption: parentFigure.Caption,
            Confidence: panel.Confidence,
            Category: parentFigure.Category.ToString().ToLowerInvariant(),
            VectorSvgPath: svgPath,
            ParentFigureId: parentFigure.Id,
            PanelLabel: panel.PanelLabel);
    }

    private static ImageCoordinatesDocument BuildCoordinatesDocument(
        string figureId,
        string documentId,
        int pageNumber,
        string category,
        string imageFile,
        int imageWidthPx,
        int imageHeightPx,
        int dpi,
        IReadOnlyList<AppliedMaskInfo> masks)
    {
        var elements = new List<ImageElementCoordinate>(masks.Count);
        foreach (var m in masks)
        {
            var polyPx = m.PixelPolygon is { Count: >= 3 }
                ? m.PixelPolygon.Select(p => new[] { p.X, p.Y }).ToArray()
                : null;
            var polyNorm = m.NormalizedPolygon is { Count: >= 3 }
                ? m.NormalizedPolygon.Select(p => new[] { p.X, p.Y }).ToArray()
                : null;

            elements.Add(new ImageElementCoordinate(
                Id: $"el_{m.Index}",
                Kind: "label",
                Text: m.Text,
                Source: m.Source,
                AppliedToImage: m.AppliedToImage,
                Style: m.Style,
                BboxPts: [m.BoundingBoxPts.X, m.BoundingBoxPts.Y, m.BoundingBoxPts.Width, m.BoundingBoxPts.Height],
                BboxPx: [m.PixelX, m.PixelY, m.PixelWidth, m.PixelHeight],
                BboxNorm: [m.NormX, m.NormY, m.NormWidth, m.NormHeight],
                PolygonPx: polyPx,
                PolygonNorm: polyNorm));
        }

        return new ImageCoordinatesDocument(
            SchemaVersion: "1.0",
            FigureId: figureId,
            DocumentId: documentId,
            PageNumber: pageNumber,
            Category: category,
            ImageFile: imageFile,
            ImageWidthPx: imageWidthPx,
            ImageHeightPx: imageHeightPx,
            Dpi: dpi,
            Elements: elements);
    }

    private static string ResolveUniqueFileStem(DocumentFigure figure, HashSet<string> usedFileNames)
    {
        string prefix = figure.Category switch
        {
            FigureCategory.Table => "tbl",
            FigureCategory.Formula => "eq",
            FigureCategory.Box => "box",
            FigureCategory.Algorithm => "algo",
            FigureCategory.Region => "reg",
            _ => "fig"
        };

        string safeNum = FigureNumberNormalizer.SanitizeForFileName(figure.FigureNumber);
        string baseStem = !string.IsNullOrWhiteSpace(safeNum)
            ? $"{prefix}_{safeNum}"
            : $"{prefix}_p{figure.PageNumber}_i{figure.Index}";

        string candidate = baseStem;
        if (!usedFileNames.Add(candidate))
        {
            candidate = $"{baseStem}_i{figure.Index}";
            int suffix = 2;
            while (!usedFileNames.Add(candidate))
                candidate = $"{baseStem}_i{figure.Index}_{suffix++}";
        }

        return candidate;
    }

    private static byte[] EncodeBitmap(RenderedRgbBitmap bmp, string format, int dpi, int quality) =>
        format == "jpg"
            ? JpegBaselineEncoder.EncodeRgb(bmp.RgbPixels, bmp.Width, bmp.Height, dpi, quality)
            : PngRgbEncoder.EncodeRgb(bmp.RgbPixels, bmp.Width, bmp.Height, dpi, quality);

    private static BoundingBox ComputeClampedRenderBox(
        BoundingBox effectiveBox,
        BoundingBox? captionBox,
        bool includeCaption,
        PdfPageInfo page,
        int dpi,
        int paddingPx)
    {
        var (left, top, cropW, cropH) = RgbCanvasPrimitives.ComputeCroppedBoundsPts(effectiveBox, page, dpi, paddingPx);
        double right = left + cropW, bottom = top + cropH;

        if (!includeCaption && captionBox is { } cap && right > cap.X && left < cap.Right)
        {
            if (cap.Y >= effectiveBox.Y + effectiveBox.Height * 0.45 && cap.Y - 1.0 > effectiveBox.Y + 12.0)
                bottom = Math.Min(bottom, cap.Y - 1.0);
            else if (cap.Bottom <= effectiveBox.Y + effectiveBox.Height * 0.55 && cap.Bottom + 1.0 < effectiveBox.Bottom - 12.0)
                top = Math.Max(top, cap.Bottom + 1.0);
        }

        return new BoundingBox(left, top, Math.Max(0.5, right - left), Math.Max(0.5, bottom - top));
    }
}
