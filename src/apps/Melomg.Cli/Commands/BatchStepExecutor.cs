using System.Text.Json;
using Melomg.Application.Documents;
using Melomg.Application.Extraction;
using Melomg.Application.Orchestration;
using Melomg.Cli.Abstractions;
using Melomg.Domain.Documents;
using Melomg.Domain.Extraction;
using Melomg.Domain.Kernel;

namespace Melomg.Cli.Commands;

public sealed class BatchStepExecutor(
    IngestPdfHandler ingestHandler,
    GetTargetHandler getHandler,
    ExtractFiguresHandler extractHandler,
    ExtractTextHandler textHandler,
    PatchTargetHandler patchHandler,
    AddManualFigureHandler addHandler,
    ListFigureMasksHandler listMasksHandler,
    AddFigureMaskHandler addMaskHandler,
    AutoMaskFigureLabelsHandler autoMaskHandler,
    RemoveFigureMaskHandler removeMaskHandler,
    ClearFigureMasksHandler clearMasksHandler,
    RenderPagesHandler renderHandler,
    LintDocumentHandler checkHandler,
    DeleteTargetHandler rmHandler)
{
    private sealed record BatchOpDescriptor(
        HashSet<string> AllowedProperties,
        Func<BatchStepExecutor, JsonElement, string, IReadOnlyList<string?>, string?, CliInvocationContext, Task<Result<string?>>> Handler);

    private static readonly Dictionary<string, BatchOpDescriptor> OpDescriptors = new(StringComparer.Ordinal)
    {
        ["ingest"] = new(
            ["op", "pdf", "out", "project", "refresh", "offline", "retainDb", "confidence", "model", "title", "quiet", "verbose"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteIngestAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["get"] = new(
            ["op", "addr", "view", "page", "category", "minConf"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteGetAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["extract"] = new(
            ["op", "addr", "selectors", "out", "format", "dpi", "padding", "quality", "includeCaption", "maskAll", "maskMatch", "maskStyle", "maskColor", "maskPadding", "tightLabelMasks", "noMasks", "detectLabels", "coords", "tableFormat", "splitPanels", "preserveVectors", "tightBounds", "contour", "meta", "keepOverlay", "retainDb", "offline", "manifest", "quiet", "verbose"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteExtractAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["text"] = new(
            ["op", "addr", "pages", "heading", "level", "noTables", "format", "includeCaptions", "includeHeaders", "noDehyphenate", "refresh", "out"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteTextAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["patch"] = new(
            ["op", "addr", "set"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecutePatchAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["add"] = new(
            ["op", "addr", "page", "bbox", "category", "caption", "label", "num", "index"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteAddAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["mask"] = new(
            ["op", "addr", "action", "bbox", "polygon", "label", "match", "style", "color", "index"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteMaskAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["render"] = new(
            ["op", "addr", "page", "all", "out", "format", "dpi", "quality", "overlay"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteRenderAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["check"] = new(
            ["op", "addr", "quiet", "verbose"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteCheckAsync(elem, stepPath, stepIds, prevId, ctx)),
        ["rm"] = new(
            ["op", "addr"],
            (exec, elem, stepPath, stepIds, prevId, ctx) => exec.ExecuteRmAsync(elem, stepPath, stepIds, prevId, ctx))
    };

    public async Task<Result<string?>> ExecuteStepAsync(
        JsonElement elem,
        string op,
        string stepPath,
        IReadOnlyList<string?> stepIds,
        string? prevId,
        CliInvocationContext context)
    {
        if (!OpDescriptors.TryGetValue(op, out var descriptor))
            return new Error("Json.ParseError", $"Unknown batch op '{op}'.", ErrorType.Validation, Path: stepPath);

        foreach (var p in elem.EnumerateObject())
        {
            if (!descriptor.AllowedProperties.Contains(p.Name))
                return new Error("Json.ParseError", $"Unrecognized property '{p.Name}' for op '{op}' at {stepPath}.", ErrorType.Validation, Path: stepPath);
        }

        return await descriptor.Handler(this, elem, stepPath, stepIds, prevId, context);
    }

    private async Task<Result<string?>> ExecuteIngestAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var pdfRes = BatchJsonReader.ResolveInterpolatedString(elem, "pdf", stepPath, stepIds, prevId);
        if (!pdfRes.IsSuccess) return pdfRes.Error!;

        var outDirRes = BatchJsonReader.ReadOptionalString(elem, "out", stepPath);
        if (!outDirRes.IsSuccess) return outDirRes.Error!;
        var projectRes = BatchJsonReader.ReadOptionalBool(elem, "project", stepPath);
        if (!projectRes.IsSuccess) return projectRes.Error!;
        var refreshRes = BatchJsonReader.ReadOptionalBool(elem, "refresh", stepPath);
        if (!refreshRes.IsSuccess) return refreshRes.Error!;
        var offlineRes = BatchJsonReader.ReadOptionalBool(elem, "offline", stepPath);
        if (!offlineRes.IsSuccess) return offlineRes.Error!;
        var retainDbRes = BatchJsonReader.ReadOptionalBool(elem, "retainDb", stepPath);
        if (!retainDbRes.IsSuccess) return retainDbRes.Error!;
        var quietRes = BatchJsonReader.ReadOptionalBool(elem, "quiet", stepPath);
        if (!quietRes.IsSuccess) return quietRes.Error!;
        var verboseRes = BatchJsonReader.ReadOptionalBool(elem, "verbose", stepPath);
        if (!verboseRes.IsSuccess) return verboseRes.Error!;
        var confRes = BatchJsonReader.ReadOptionalDouble(elem, "confidence", stepPath);
        if (!confRes.IsSuccess) return confRes.Error!;
        var modelRes = BatchJsonReader.ReadOptionalString(elem, "model", stepPath);
        if (!modelRes.IsSuccess) return modelRes.Error!;
        var titleRes = BatchJsonReader.ReadOptionalString(elem, "title", stepPath);
        if (!titleRes.IsSuccess) return titleRes.Error!;

        var res = await ingestHandler.HandleAsync(
            new IngestPdfCommand(
                pdfRes.Value!,
                outDirRes.Value ?? context.GlobalOptions.OutputDirectory,
                projectRes.Value,
                refreshRes.Value,
                confRes.Value,
                modelRes.Value ?? context.GlobalOptions.ModelPath,
                titleRes.Value,
                offlineRes.Value,
                retainDbRes.Value || projectRes.Value,
                quietRes.Value,
                verboseRes.Value),
            context.CancellationToken);
        return res.IsSuccess ? Result<string?>.Success(res.Value.Id) : res.Error!;
    }

    private async Task<Result<string?>> ExecuteGetAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;

        var viewRes = BatchJsonReader.ReadOptionalString(elem, "view", stepPath);
        if (!viewRes.IsSuccess) return viewRes.Error!;

        ViewMode view;
        if (viewRes.Value is null)
        {
            view = ViewMode.Outline;
        }
        else
        {
            switch (viewRes.Value.Trim().ToLowerInvariant())
            {
                case "outline": view = ViewMode.Outline; break;
                case "full": view = ViewMode.Full; break;
                case "ids": view = ViewMode.Ids; break;
                default:
                    return new Error("Cli.InvalidView", $"View '{viewRes.Value}' must be outline, full, or ids.", ErrorType.Validation, Path: $"{stepPath}.view");
            }
        }

        var pageRes = BatchJsonReader.ReadOptionalInt(elem, "page", stepPath);
        if (!pageRes.IsSuccess) return pageRes.Error!;
        var categoryRes = BatchJsonReader.ReadOptionalString(elem, "category", stepPath);
        if (!categoryRes.IsSuccess) return categoryRes.Error!;
        var minConfRes = BatchJsonReader.ReadOptionalDouble(elem, "minConf", stepPath);
        if (!minConfRes.IsSuccess) return minConfRes.Error!;

        var res = await getHandler.HandleAsync(
            new GetTargetQuery(addrRes.Value!, view, pageRes.Value, categoryRes.Value, minConfRes.Value), context.CancellationToken);
        return res.IsSuccess ? Result<string?>.Success(res.Value.Figure?.FigureId ?? res.Value.DocumentId) : res.Error!;
    }

    private async Task<Result<string?>> ExecuteExtractAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;

        List<string>? selectors = null;
        if (elem.TryGetProperty("selectors", out var selArr) && selArr.ValueKind != JsonValueKind.Null)
        {
            if (selArr.ValueKind != JsonValueKind.Array)
                return new Error("Json.ParseError", "'selectors' must be an array of strings.", ErrorType.Validation, Path: $"{stepPath}.selectors");

            selectors = [];
            int selIdx = 0;
            foreach (var item in selArr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } s)
                    return new Error("Json.ParseError", "Every item in 'selectors' must be a string.", ErrorType.Validation, Path: $"{stepPath}.selectors[{selIdx}]");
                selectors.Add(s);
                selIdx++;
            }
        }

        var outDirRes = BatchJsonReader.ReadOptionalString(elem, "out", stepPath);
        if (!outDirRes.IsSuccess) return outDirRes.Error!;
        var formatRes = BatchJsonReader.ReadOptionalString(elem, "format", stepPath);
        if (!formatRes.IsSuccess) return formatRes.Error!;
        var dpiRes = BatchJsonReader.ReadOptionalInt(elem, "dpi", stepPath);
        if (!dpiRes.IsSuccess) return dpiRes.Error!;
        var paddingRes = BatchJsonReader.ReadOptionalInt(elem, "padding", stepPath);
        if (!paddingRes.IsSuccess) return paddingRes.Error!;
        var qualityRes = BatchJsonReader.ReadOptionalQuality(elem, "quality", stepPath);
        if (!qualityRes.IsSuccess) return qualityRes.Error!;
        var includeCaptionRes = BatchJsonReader.ReadOptionalBool(elem, "includeCaption", stepPath);
        if (!includeCaptionRes.IsSuccess) return includeCaptionRes.Error!;
        var maskAllRes = BatchJsonReader.ReadOptionalBool(elem, "maskAll", stepPath);
        if (!maskAllRes.IsSuccess) return maskAllRes.Error!;
        var maskMatchRes = BatchJsonReader.ReadOptionalString(elem, "maskMatch", stepPath);
        if (!maskMatchRes.IsSuccess) return maskMatchRes.Error!;
        var maskStyleRes = BatchJsonReader.ReadOptionalString(elem, "maskStyle", stepPath);
        if (!maskStyleRes.IsSuccess) return maskStyleRes.Error!;
        var maskColorRes = BatchJsonReader.ReadOptionalString(elem, "maskColor", stepPath);
        if (!maskColorRes.IsSuccess) return maskColorRes.Error!;
        var noMasksRes = BatchJsonReader.ReadOptionalBool(elem, "noMasks", stepPath);
        if (!noMasksRes.IsSuccess) return noMasksRes.Error!;
        var detectLabelsRes = BatchJsonReader.ReadOptionalBool(elem, "detectLabels", stepPath);
        if (!detectLabelsRes.IsSuccess) return detectLabelsRes.Error!;
        var coordsRes = BatchJsonReader.ReadOptionalBool(elem, "coords", stepPath);
        if (!coordsRes.IsSuccess) return coordsRes.Error!;
        var tableFmtRes = BatchJsonReader.ReadOptionalString(elem, "tableFormat", stepPath);
        if (!tableFmtRes.IsSuccess) return tableFmtRes.Error!;
        var maskPadRes = BatchJsonReader.ReadOptionalInt(elem, "maskPadding", stepPath);
        if (!maskPadRes.IsSuccess) return maskPadRes.Error!;
        var tightLblRes = BatchJsonReader.ReadOptionalBool(elem, "tightLabelMasks", stepPath);
        if (!tightLblRes.IsSuccess) return tightLblRes.Error!;
        var splitPanelsRes = BatchJsonReader.ReadOptionalBool(elem, "splitPanels", stepPath);
        if (!splitPanelsRes.IsSuccess) return splitPanelsRes.Error!;
        var preserveVecRes = BatchJsonReader.ReadOptionalBool(elem, "preserveVectors", stepPath);
        if (!preserveVecRes.IsSuccess) return preserveVecRes.Error!;
        var tightBoundsRes = BatchJsonReader.ReadOptionalBool(elem, "tightBounds", stepPath);
        if (!tightBoundsRes.IsSuccess) return tightBoundsRes.Error!;
        var contourRes = BatchJsonReader.ReadOptionalBool(elem, "contour", stepPath);
        if (!contourRes.IsSuccess) return contourRes.Error!;
        var metaRes = BatchJsonReader.ReadOptionalBool(elem, "meta", stepPath);
        if (!metaRes.IsSuccess) return metaRes.Error!;
        var keepOverlayRes = BatchJsonReader.ReadOptionalBool(elem, "keepOverlay", stepPath);
        if (!keepOverlayRes.IsSuccess) return keepOverlayRes.Error!;
        var retainDbRes = BatchJsonReader.ReadOptionalBool(elem, "retainDb", stepPath);
        if (!retainDbRes.IsSuccess) return retainDbRes.Error!;
        var offlineRes = BatchJsonReader.ReadOptionalBool(elem, "offline", stepPath);
        if (!offlineRes.IsSuccess) return offlineRes.Error!;
        var manifestRes = BatchJsonReader.ReadOptionalBool(elem, "manifest", stepPath);
        if (!manifestRes.IsSuccess) return manifestRes.Error!;
        var quietRes = BatchJsonReader.ReadOptionalBool(elem, "quiet", stepPath);
        if (!quietRes.IsSuccess) return quietRes.Error!;
        var verboseRes = BatchJsonReader.ReadOptionalBool(elem, "verbose", stepPath);
        if (!verboseRes.IsSuccess) return verboseRes.Error!;

        var res = await extractHandler.HandleAsync(new ExtractFiguresCommand(
            addrRes.Value!, selectors, outDirRes.Value ?? context.GlobalOptions.OutputDirectory,
            formatRes.Value ?? "png", dpiRes.Value, paddingRes.Value ?? ExtractionOptions.DefaultPaddingPx,
            includeCaptionRes.Value, maskAllRes.Value, maskMatchRes.Value, noMasksRes.Value,
            maskStyleRes.Value, maskColorRes.Value, qualityRes.Value,
            metaRes.Value, keepOverlayRes.Value,
            retainDbRes.Value, offlineRes.Value, context.GlobalOptions.ModelPath,
            EmitManifest: manifestRes.Value, Quiet: quietRes.Value, Verbose: verboseRes.Value,
            DetectLabelsOnly: detectLabelsRes.Value, TightBounds: tightBoundsRes.Value, ExtractContour: contourRes.Value,
            TableFormat: tableFmtRes.Value, EmitCoords: coordsRes.Value, TightLabelMasks: tightLblRes.Value,
            MaskPaddingPx: maskPadRes.Value, SplitPanels: splitPanelsRes.Value, PreserveVectors: preserveVecRes.Value), context.CancellationToken);

        return res.IsSuccess ? Result<string?>.Success(res.Value.DocumentId) : res.Error!;
    }

    private async Task<Result<string?>> ExecuteTextAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;
        var pagesRes = BatchJsonReader.ReadOptionalString(elem, "pages", stepPath);
        if (!pagesRes.IsSuccess) return pagesRes.Error!;
        var headingRes = BatchJsonReader.ReadOptionalString(elem, "heading", stepPath);
        if (!headingRes.IsSuccess) return headingRes.Error!;
        var levelRes = BatchJsonReader.ReadOptionalInt(elem, "level", stepPath);
        if (!levelRes.IsSuccess) return levelRes.Error!;
        var noTablesRes = BatchJsonReader.ReadOptionalBool(elem, "noTables", stepPath);
        if (!noTablesRes.IsSuccess) return noTablesRes.Error!;
        var formatRes = BatchJsonReader.ReadOptionalString(elem, "format", stepPath);
        if (!formatRes.IsSuccess) return formatRes.Error!;
        var incCapRes = BatchJsonReader.ReadOptionalBool(elem, "includeCaptions", stepPath);
        if (!incCapRes.IsSuccess) return incCapRes.Error!;
        var incHdrRes = BatchJsonReader.ReadOptionalBool(elem, "includeHeaders", stepPath);
        if (!incHdrRes.IsSuccess) return incHdrRes.Error!;
        var noDehypRes = BatchJsonReader.ReadOptionalBool(elem, "noDehyphenate", stepPath);
        if (!noDehypRes.IsSuccess) return noDehypRes.Error!;
        var refreshRes = BatchJsonReader.ReadOptionalBool(elem, "refresh", stepPath);
        if (!refreshRes.IsSuccess) return refreshRes.Error!;
        var outRes = BatchJsonReader.ReadOptionalString(elem, "out", stepPath);
        if (!outRes.IsSuccess) return outRes.Error!;

        var res = await textHandler.HandleAsync(new ExtractTextCommand(
            addrRes.Value!, pagesRes.Value, formatRes.Value ?? "json", incCapRes.Value,
            !incHdrRes.Value, !noDehypRes.Value, NormalizeLigatures: true, refreshRes.Value,
            outRes.Value ?? context.GlobalOptions.OutputDirectory,
            headingRes.Value, levelRes.Value, !noTablesRes.Value), context.CancellationToken);
        return res.IsSuccess ? Result<string?>.Success(res.Value.DocumentId ?? res.Value.SourcePdfPath) : res.Error!;
    }

    private async Task<Result<string?>> ExecutePatchAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;
        if (!elem.TryGetProperty("set", out var setObj) || setObj.ValueKind != JsonValueKind.Object)
            return new Error("Json.ParseError", "patch requires a 'set' object.", ErrorType.Validation, Path: $"{stepPath}.set");

        string setPath = $"{stepPath}.set";
        foreach (var p in setObj.EnumerateObject())
        {
            if (!CliCommandHelpers.IsAllowedPatchProperty(p.Name))
                return new Error("Json.ParseError", $"Unrecognized patch property '{p.Name}'.", ErrorType.Validation, Path: $"{setPath}.{p.Name}");
        }

        var titleRes = BatchJsonReader.ReadOptionalString(setObj, "title", setPath);
        if (!titleRes.IsSuccess) return titleRes.Error!;
        var captionRes = BatchJsonReader.ReadOptionalString(setObj, "caption", setPath);
        if (!captionRes.IsSuccess) return captionRes.Error!;
        var labelRes = BatchJsonReader.ReadOptionalString(setObj, "label", setPath);
        if (!labelRes.IsSuccess) return labelRes.Error!;
        var numRes = BatchJsonReader.ReadOptionalString(setObj, "num", setPath);
        if (!numRes.IsSuccess) return numRes.Error!;
        var categoryRes = BatchJsonReader.ReadOptionalString(setObj, "category", setPath);
        if (!categoryRes.IsSuccess) return categoryRes.Error!;
        var moveRes = BatchJsonReader.ReadOptionalString(setObj, "move", setPath);
        if (!moveRes.IsSuccess) return moveRes.Error!;

        BoundingBox? bbox = null;
        if (setObj.TryGetProperty("bbox", out var bboxEl) && bboxEl.ValueKind != JsonValueKind.Null)
        {
            if (!BatchJsonReader.TryParseBboxArray(bboxEl, out bbox))
                return new Error("Json.ParseError", "'bbox' must be [x, y, w, h].", ErrorType.Validation, Path: $"{setPath}.bbox");
        }

        int? moveIdx = null;
        ReorderMode? moveMode = null;
        if (!string.IsNullOrWhiteSpace(moveRes.Value))
        {
            if (!CliCommandHelpers.TryParseMoveSpec(moveRes.Value, out int mIdx, out var mMode))
                return new Error("Cli.InvalidMode", $"Invalid move '{moveRes.Value}'.", ErrorType.Validation, Path: $"{setPath}.move");
            moveIdx = mIdx;
            moveMode = mMode;
        }

        var res = await patchHandler.HandleAsync(
            new PatchTargetCommand(addrRes.Value!, titleRes.Value, bbox, captionRes.Value, labelRes.Value, numRes.Value, categoryRes.Value, moveIdx, moveMode),
            context.CancellationToken);
        return res.IsSuccess ? Result<string?>.Success(res.Value.TargetId) : res.Error!;
    }

    private async Task<Result<string?>> ExecuteAddAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;
        var pageRes = BatchJsonReader.ReadOptionalInt(elem, "page", stepPath);
        if (!pageRes.IsSuccess) return pageRes.Error!;
        if (!pageRes.Value.HasValue)
            return new Error("Json.ParseError", "add requires 'page'.", ErrorType.Validation, Path: $"{stepPath}.page");
        if (!elem.TryGetProperty("bbox", out var bboxEl) || !BatchJsonReader.TryParseBboxArray(bboxEl, out var bbox) || bbox is null)
            return new Error("Json.ParseError", "add requires 'bbox': [x, y, w, h].", ErrorType.Validation, Path: $"{stepPath}.bbox");

        var categoryRes = BatchJsonReader.ReadOptionalString(elem, "category", stepPath);
        if (!categoryRes.IsSuccess) return categoryRes.Error!;
        var captionRes = BatchJsonReader.ReadOptionalString(elem, "caption", stepPath);
        if (!captionRes.IsSuccess) return captionRes.Error!;
        var labelRes = BatchJsonReader.ReadOptionalString(elem, "label", stepPath);
        if (!labelRes.IsSuccess) return labelRes.Error!;
        var numRes = BatchJsonReader.ReadOptionalString(elem, "num", stepPath);
        if (!numRes.IsSuccess) return numRes.Error!;
        var indexRes = BatchJsonReader.ReadOptionalInt(elem, "index", stepPath);
        if (!indexRes.IsSuccess) return indexRes.Error!;

        var res = await addHandler.HandleAsync(
            new AddManualFigureCommand(addrRes.Value!, pageRes.Value.Value, bbox.X, bbox.Y, bbox.Width, bbox.Height, categoryRes.Value, captionRes.Value, labelRes.Value, numRes.Value, indexRes.Value),
            context.CancellationToken);
        return res.IsSuccess ? Result<string?>.Success(res.Value.FigureId) : res.Error!;
    }

    private async Task<Result<string?>> ExecuteMaskAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;
        var actionRes = BatchJsonReader.ReadOptionalString(elem, "action", stepPath);
        if (!actionRes.IsSuccess) return actionRes.Error!;
        if (string.IsNullOrWhiteSpace(actionRes.Value))
            return new Error("Json.ParseError", "mask requires 'action' (ls|add|auto|rm|clear).", ErrorType.Validation, Path: $"{stepPath}.action");

        var ct = context.CancellationToken;
        switch (actionRes.Value.Trim().ToLowerInvariant())
        {
            case "ls":
                var lsRes = await listMasksHandler.HandleAsync(new ListFigureMasksQuery(addrRes.Value!), ct);
                return lsRes.IsSuccess ? Result<string?>.Success(lsRes.Value.FigureId) : lsRes.Error!;
            case "add":
            {
                var labelRes = BatchJsonReader.ReadOptionalString(elem, "label", stepPath);
                if (!labelRes.IsSuccess) return labelRes.Error!;
                var styleRes = BatchJsonReader.ReadOptionalString(elem, "style", stepPath);
                if (!styleRes.IsSuccess) return styleRes.Error!;
                var colorRes = BatchJsonReader.ReadOptionalString(elem, "color", stepPath);
                if (!colorRes.IsSuccess) return colorRes.Error!;

                if (elem.TryGetProperty("polygon", out var polyEl) && polyEl.ValueKind != JsonValueKind.Null)
                {
                    var polyRes = PolygonRegion.TryParse(polyEl.GetRawText());
                    if (!polyRes.IsSuccess)
                        return new Error("Json.ParseError", polyRes.Error!.Description, ErrorType.Validation, Path: $"{stepPath}.polygon");
                    var pbb = polyRes.Value.ComputeBoundingBox();
                    var addPolyRes = await addMaskHandler.HandleAsync(
                        new AddFigureMaskCommand(addrRes.Value!, pbb.X, pbb.Y, pbb.Width, pbb.Height, labelRes.Value, styleRes.Value, colorRes.Value, polyRes.Value.Points), ct);
                    return addPolyRes.IsSuccess ? Result<string?>.Success(addPolyRes.Value.FigureId) : addPolyRes.Error!;
                }

                if (!elem.TryGetProperty("bbox", out var maskBboxEl) || !BatchJsonReader.TryParseBboxArray(maskBboxEl, out var maskBbox) || maskBbox is null)
                    return new Error("Json.ParseError", "mask add requires 'bbox': [x, y, w, h] or 'polygon': [[x,y],...].", ErrorType.Validation, Path: $"{stepPath}.bbox");

                var addMaskRes = await addMaskHandler.HandleAsync(
                    new AddFigureMaskCommand(addrRes.Value!, maskBbox.X, maskBbox.Y, maskBbox.Width, maskBbox.Height, labelRes.Value, styleRes.Value, colorRes.Value), ct);
                return addMaskRes.IsSuccess ? Result<string?>.Success(addMaskRes.Value.FigureId) : addMaskRes.Error!;
            }
            case "auto":
            {
                var matchRes = BatchJsonReader.ReadOptionalString(elem, "match", stepPath);
                if (!matchRes.IsSuccess) return matchRes.Error!;
                var styleRes = BatchJsonReader.ReadOptionalString(elem, "style", stepPath);
                if (!styleRes.IsSuccess) return styleRes.Error!;
                var colorRes = BatchJsonReader.ReadOptionalString(elem, "color", stepPath);
                if (!colorRes.IsSuccess) return colorRes.Error!;

                var autoRes = await autoMaskHandler.HandleAsync(
                    new AutoMaskFigureLabelsCommand(addrRes.Value!, matchRes.Value, styleRes.Value, colorRes.Value), ct);
                return autoRes.IsSuccess ? Result<string?>.Success(autoRes.Value.FigureId) : autoRes.Error!;
            }
            case "rm":
            {
                var mIdxRes = BatchJsonReader.ReadOptionalInt(elem, "index", stepPath);
                if (!mIdxRes.IsSuccess) return mIdxRes.Error!;
                if (!mIdxRes.Value.HasValue)
                    return new Error("Json.ParseError", "mask rm requires 'index'.", ErrorType.Validation, Path: $"{stepPath}.index");
                var rmRes = await removeMaskHandler.HandleAsync(new RemoveFigureMaskCommand(addrRes.Value!, mIdxRes.Value.Value), ct);
                return rmRes.IsSuccess ? Result<string?>.Success(rmRes.Value.FigureId) : rmRes.Error!;
            }
            case "clear":
                var clrRes = await clearMasksHandler.HandleAsync(new ClearFigureMasksCommand(addrRes.Value!), ct);
                return clrRes.IsSuccess ? Result<string?>.Success(clrRes.Value.FigureId) : clrRes.Error!;
            default:
                return new Error("Cli.InvalidArgs", $"Unsupported batch mask action '{actionRes.Value}'.", ErrorType.Validation, Path: $"{stepPath}.action");
        }
    }

    private async Task<Result<string?>> ExecuteRenderAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;
        var pageRes = BatchJsonReader.ReadOptionalInt(elem, "page", stepPath);
        if (!pageRes.IsSuccess) return pageRes.Error!;
        var allRes = BatchJsonReader.ReadOptionalBool(elem, "all", stepPath);
        if (!allRes.IsSuccess) return allRes.Error!;
        var outDirRes = BatchJsonReader.ReadOptionalString(elem, "out", stepPath);
        if (!outDirRes.IsSuccess) return outDirRes.Error!;
        var formatRes = BatchJsonReader.ReadOptionalString(elem, "format", stepPath);
        if (!formatRes.IsSuccess) return formatRes.Error!;
        var dpiRes = BatchJsonReader.ReadOptionalInt(elem, "dpi", stepPath);
        if (!dpiRes.IsSuccess) return dpiRes.Error!;
        var qualityRes = BatchJsonReader.ReadOptionalQuality(elem, "quality", stepPath);
        if (!qualityRes.IsSuccess) return qualityRes.Error!;
        var overlayRes = BatchJsonReader.ReadOptionalBool(elem, "overlay", stepPath);
        if (!overlayRes.IsSuccess) return overlayRes.Error!;

        var res = await renderHandler.HandleAsync(
            new RenderPagesCommand(
                addrRes.Value!, pageRes.Value, allRes.Value,
                outDirRes.Value ?? context.GlobalOptions.OutputDirectory,
                formatRes.Value ?? "png", dpiRes.Value, overlayRes.Value, qualityRes.Value),
            context.CancellationToken);
        return res.IsSuccess ? Result<string?>.Success(res.Value.DocumentId) : res.Error!;
    }

    private async Task<Result<string?>> ExecuteCheckAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;
        var quietRes = BatchJsonReader.ReadOptionalBool(elem, "quiet", stepPath);
        if (!quietRes.IsSuccess) return quietRes.Error!;
        var verboseRes = BatchJsonReader.ReadOptionalBool(elem, "verbose", stepPath);
        if (!verboseRes.IsSuccess) return verboseRes.Error!;
        var res = await checkHandler.HandleAsync(new LintDocumentQuery(addrRes.Value!, quietRes.Value, verboseRes.Value), context.CancellationToken);
        if (!res.IsSuccess) return res.Error!;
        if (!res.Value.IsClean)
            return new Error("Lint.Failed", $"Check failed with {res.Value.ErrorCount} error(s).", ErrorType.Validation, Path: stepPath);
        return Result<string?>.Success(res.Value.TargetId);
    }

    private async Task<Result<string?>> ExecuteRmAsync(
        JsonElement elem, string stepPath, IReadOnlyList<string?> stepIds, string? prevId, CliInvocationContext context)
    {
        var addrRes = BatchJsonReader.ResolveInterpolatedString(elem, "addr", stepPath, stepIds, prevId);
        if (!addrRes.IsSuccess) return addrRes.Error!;
        var res = await rmHandler.HandleAsync(new DeleteTargetCommand(addrRes.Value!), context.CancellationToken);
        return res.IsSuccess ? Result<string?>.Success(res.Value.DeletedId) : res.Error!;
    }
}
