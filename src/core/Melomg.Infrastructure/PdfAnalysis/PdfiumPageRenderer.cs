using System.Runtime.InteropServices;
using Melomg.Application.Kernel;
using Melomg.Application.PdfAnalysis;
using Melomg.Domain.Documents;
using Melomg.Domain.Kernel;
using Melomg.Infrastructure.Documents;
using PDFiumCore;

namespace Melomg.Infrastructure.PdfAnalysis;

/// <summary>
/// Cross-platform PDF page and sub-region renderer backed by PDFium (<c>PDFiumCore</c>).
/// Operates on pinned in-memory PDF bytes (zero OS file locks) and serializes PDFium calls
/// behind a process-wide lock since PDFium is not thread-safe.
/// </summary>
public sealed class PdfiumPageRenderer : IPdfPageRenderer
{
    private static readonly Lock PdfiumLock = new();
    private static bool s_initialized;

    private static void EnsureInitializedLocked()
    {
        if (s_initialized)
            return;

        fpdfview.FPDF_InitLibrary();
        s_initialized = true;
    }

    public async Task<Result<IPdfRenderSession>> OpenSessionAsync(
        string pdfPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath))
            return DocumentErrors.PdfFileNotFound(pdfPath ?? string.Empty);

        byte[] pdfBytes = await File.ReadAllBytesAsync(pdfPath, cancellationToken);
        if (pdfBytes.Length == 0)
            return DocumentErrors.InvalidPdfFormat(pdfPath, "PDF file is empty.");

        GCHandle pinnedHandle = default;
        FpdfDocumentT? doc = null;

        try
        {
            pinnedHandle = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
            IntPtr dataPtr = pinnedHandle.AddrOfPinnedObject();

            int pageCount;
            lock (PdfiumLock)
            {
                EnsureInitializedLocked();
                doc = fpdfview.FPDF_LoadMemDocument(dataPtr, pdfBytes.Length, null);
                if (doc is null || doc.__Instance == IntPtr.Zero)
                {
                    pinnedHandle.Free();
                    return DocumentErrors.InvalidPdfFormat(pdfPath, "PDFium failed to load PDF document.");
                }

                pageCount = fpdfview.FPDF_GetPageCount(doc);
                if (pageCount <= 0)
                {
                    fpdfview.FPDF_CloseDocument(doc);
                    pinnedHandle.Free();
                    return DocumentErrors.InvalidPdfFormat(pdfPath, "PDFium opened 0 pages.");
                }
            }

            var session = new PdfiumRenderSession(pdfPath, doc, pinnedHandle, pageCount);
            return Result<IPdfRenderSession>.Success(session);
        }
        catch (OperationCanceledException)
        {
            CleanupOnFailure(doc, pinnedHandle);
            throw;
        }
        catch (Exception ex)
        {
            CleanupOnFailure(doc, pinnedHandle);
            return DocumentErrors.PdfRenderFailed(pdfPath, 0, ex.Message);
        }
    }

    private static void CleanupOnFailure(FpdfDocumentT? doc, GCHandle pinnedHandle)
    {
        if (doc is not null && doc.__Instance != IntPtr.Zero)
        {
            lock (PdfiumLock)
            {
                try { fpdfview.FPDF_CloseDocument(doc); } catch { }
            }
        }

        if (pinnedHandle.IsAllocated)
            pinnedHandle.Free();
    }

    private sealed class PdfiumRenderSession(
        string pdfPath,
        FpdfDocumentT doc,
        GCHandle pinnedBytesHandle,
        int pageCount) : IPdfRenderSession
    {
        private bool _disposed;

        public int PageCount => pageCount;
        public string RenderEngine => "pdfium";

        public Task<Result<RenderedRgbBitmap>> RenderPageAsync(
            int pageNumber,
            int dpi,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(RenderCore(
                pageNumber,
                dpi,
                (pageWidthPts, pageHeightPts) =>
                {
                    double rawW = pageWidthPts * (dpi / 72.0);
                    double rawH = pageHeightPts * (dpi / 72.0);
                    return (0.0, 0.0, pageWidthPts, pageHeightPts, rawW, rawH, 8192.0);
                }));
        }

        public Task<Result<RenderedRgbBitmap>> RenderRegionAsync(
            int pageNumber,
            PdfPageInfo pageInfo,
            BoundingBox regionPts,
            int dpi,
            int paddingPx,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(RenderCore(
                pageNumber,
                dpi,
                (pageWidthPts, pageHeightPts) =>
                {
                    var (cropLeftPts, cropTopPts, cropWidthPts, cropHeightPts) =
                        RgbCanvasPrimitives.ComputeCroppedBoundsPts(regionPts, pageInfo, dpi, paddingPx);

                    double scaleX = pageWidthPts / Math.Max(1.0, pageInfo.WidthPts);
                    double scaleY = pageHeightPts / Math.Max(1.0, pageInfo.HeightPts);

                    double sx = Math.Clamp(cropLeftPts * scaleX, 0.0, Math.Max(0.0, pageWidthPts - 1.0));
                    double sy = Math.Clamp(cropTopPts * scaleY, 0.0, Math.Max(0.0, pageHeightPts - 1.0));
                    double sw = Math.Clamp(cropWidthPts * scaleX, 1.0, pageWidthPts - sx);
                    double sh = Math.Clamp(cropHeightPts * scaleY, 1.0, pageHeightPts - sy);

                    double rawW = cropWidthPts * (dpi / 72.0);
                    double rawH = cropHeightPts * (dpi / 72.0);
                    return (sx, sy, sw, sh, rawW, rawH, 4096.0);
                }));
        }

        private Result<RenderedRgbBitmap> RenderCore(
            int pageNumber,
            int dpi,
            Func<double, double, (double CropX, double CropY, double CropW, double CropH, double RawW, double RawH, double MaxDim)> computeBounds)
        {
            if (pageNumber < 1 || pageNumber > PageCount)
                return DocumentErrors.InvalidPageNumber(pageNumber, PageCount);

            lock (PdfiumLock)
            {
                if (_disposed)
                    return DocumentErrors.PdfRenderFailed(pdfPath, pageNumber, "PDF render session has been disposed.");

                FpdfPageT? page = null;
                FpdfBitmapT? bitmap = null;
                try
                {
                    page = fpdfview.FPDF_LoadPage(doc, pageNumber - 1);
                    if (page is null || page.__Instance == IntPtr.Zero)
                        return DocumentErrors.PdfRenderFailed(pdfPath, pageNumber, $"PDFium failed to load page {pageNumber}.");

                    double pageWidthPts = Math.Max(1.0, fpdfview.FPDF_GetPageWidth(page));
                    double pageHeightPts = Math.Max(1.0, fpdfview.FPDF_GetPageHeight(page));

                    var (cropX, cropY, cropW, cropH, rawW, rawH, maxDim) = computeBounds(pageWidthPts, pageHeightPts);
                    double capScale = Math.Min(1.0, Math.Min(maxDim / Math.Max(1.0, rawW), maxDim / Math.Max(1.0, rawH)));
                    int destW = Math.Max(16, (int)Math.Round(rawW * capScale));
                    int destH = Math.Max(16, (int)Math.Round(rawH * capScale));

                    bitmap = fpdfview.FPDFBitmapCreate(destW, destH, 0);
                    if (bitmap is null || bitmap.__Instance == IntPtr.Zero)
                        return DocumentErrors.PdfRenderFailed(pdfPath, pageNumber, $"PDFium failed to allocate {destW}x{destH} bitmap.");

                    fpdfview.FPDFBitmapFillRect(bitmap, 0, 0, destW, destH, 0xFFFFFFFFu);

                    double pxPerPtX = destW / Math.Max(1.0, cropW);
                    double pxPerPtY = destH / Math.Max(1.0, cropH);
                    int fullSizeX = Math.Max(destW, (int)Math.Round(pageWidthPts * pxPerPtX));
                    int fullSizeY = Math.Max(destH, (int)Math.Round(pageHeightPts * pxPerPtY));
                    int startX = -(int)Math.Round(cropX * pxPerPtX);
                    int startY = -(int)Math.Round(cropY * pxPerPtY);

                    int flags = (int)RenderFlags.RenderAnnotations;
                    fpdfview.FPDF_RenderPageBitmap(bitmap, page, startX, startY, fullSizeX, fullSizeY, 0, flags);

                    IntPtr bufferPtr = fpdfview.FPDFBitmapGetBuffer(bitmap);
                    int stride = fpdfview.FPDFBitmapGetStride(bitmap);
                    if (bufferPtr == IntPtr.Zero || stride < destW * 4)
                        return DocumentErrors.PdfRenderFailed(pdfPath, pageNumber, "PDFium returned an invalid bitmap buffer.");

                    byte[] rgb = ConvertBgrxBufferToRgb(bufferPtr, destW, destH, stride);
                    return new RenderedRgbBitmap(destW, destH, dpi, rgb, RenderEngine);
                }
                catch (Exception ex)
                {
                    return DocumentErrors.PdfRenderFailed(pdfPath, pageNumber, ex.Message);
                }
                finally
                {
                    if (bitmap is not null && bitmap.__Instance != IntPtr.Zero)
                        fpdfview.FPDFBitmapDestroy(bitmap);
                    if (page is not null && page.__Instance != IntPtr.Zero)
                        fpdfview.FPDF_ClosePage(page);
                }
            }
        }

        private static byte[] ConvertBgrxBufferToRgb(IntPtr bufferPtr, int width, int height, int stride)
        {
            var rgb = new byte[width * height * 3];
            var rowBuf = new byte[stride];
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(bufferPtr, y * stride), rowBuf, 0, stride);
                int dstBase = y * width * 3;
                for (int x = 0; x < width; x++)
                {
                    int sp = x * 4;
                    int dp = dstBase + x * 3;
                    rgb[dp] = rowBuf[sp + 2];     // R
                    rgb[dp + 1] = rowBuf[sp + 1]; // G
                    rgb[dp + 2] = rowBuf[sp];     // B
                }
            }

            return rgb;
        }

        public ValueTask DisposeAsync()
        {
            lock (PdfiumLock)
            {
                if (_disposed)
                    return ValueTask.CompletedTask;

                _disposed = true;
                try { fpdfview.FPDF_CloseDocument(doc); } catch { }
                if (pinnedBytesHandle.IsAllocated)
                    pinnedBytesHandle.Free();
            }

            return ValueTask.CompletedTask;
        }
    }
}
