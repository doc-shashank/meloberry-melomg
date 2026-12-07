using Melomg.Application.Abstractions;
using Melomg.Infrastructure.Extraction;
using Melomg.Infrastructure.Onnx;
using Melomg.Infrastructure.Pdf;
using Melomg.Infrastructure.Persistence;
using Melomg.Infrastructure.Services;
using Melomg.Infrastructure.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Melomg.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, Action<MelomgStorageOptions>? configure = null)
    {
        var options = new MelomgStorageOptions();
        configure?.Invoke(options);
        options.TryMigrateLegacyAppDataIfNeeded();

        services.AddSingleton(options);
        services.AddSingleton<IWorkingDirectoryProvider, WorkingDirectoryProvider>();
        services.AddSingleton<IIdGenerator, MonotonicTimestampIdGenerator>();

        services.AddSingleton<OnnxProtobufEngine>();
        services.AddSingleton<IOnnxModelInspector>(sp => sp.GetRequiredService<OnnxProtobufEngine>());
        services.AddSingleton<NativeOnnxRuntimeSessionHost>();
        services.AddSingleton<OnnxRuntimeManager>();
        services.AddSingleton<IOnnxRuntimeManager>(sp => sp.GetRequiredService<OnnxRuntimeManager>());
        services.AddSingleton<IPdfPageRenderer, WindowsPdfPageRenderer>();

        services.AddSingleton<HybridOnnxPdfIngestionEngine>();
        services.AddSingleton<IPdfIngestionEngine>(sp => sp.GetRequiredService<HybridOnnxPdfIngestionEngine>());
        services.AddSingleton<IFigureLabelDetector>(sp => sp.GetRequiredService<HybridOnnxPdfIngestionEngine>());
        services.AddSingleton<IPdfTextExtractor, PdfTextStructureExtractor>();
        services.AddSingleton<IFigureContourSegmenter, OnnxSegmentationRunner>();
        services.AddSingleton<IBitmapTextBoxDetector, OnnxTextBoxDetector>();

        services.AddSingleton<PngJpegFigureExtractor>();
        services.AddSingleton<IFigureImageExtractor>(sp => sp.GetRequiredService<PngJpegFigureExtractor>());
        services.AddSingleton<IPageSnapshotExporter>(sp => sp.GetRequiredService<PngJpegFigureExtractor>());

        services.AddSingleton<IQaOverlayStore, FileSystemQaOverlayStore>();
        services.AddSingleton<SqliteModelSettingsRepository>();
        services.AddSingleton<IModelSettingsRepository>(sp => sp.GetRequiredService<SqliteModelSettingsRepository>());
        services.AddSingleton<IDefaultSettingsRepository>(sp => sp.GetRequiredService<SqliteModelSettingsRepository>());
        services.AddSingleton<IControlPanelHost, HttpControlPanelHost>();
        services.AddSingleton<IDocumentCacheStore, DocumentCacheStore>();
        services.AddScoped<IDocumentWorkspaceRepository, SqliteDocumentWorkspaceRepository>();
        return services;
    }
}
