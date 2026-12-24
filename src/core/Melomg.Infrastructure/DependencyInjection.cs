using Melomg.Application.Configuration;
using Melomg.Application.Documents;
using Melomg.Application.Extraction;
using Melomg.Application.Kernel;
using Melomg.Application.Models;
using Melomg.Application.PdfAnalysis;
using Melomg.Infrastructure.Configuration;
using Melomg.Infrastructure.Documents;
using Melomg.Infrastructure.Extraction;
using Melomg.Infrastructure.Kernel;
using Melomg.Infrastructure.Models;
using Melomg.Infrastructure.PdfAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace Melomg.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, Action<MelomgStorageOptions>? configure = null) =>
        services
            .AddInfrastructureKernel(configure)
            .AddInfrastructureDocumentsDomain()
            .AddInfrastructureModelsDomain()
            .AddInfrastructurePdfAnalysisDomain()
            .AddInfrastructureExtractionDomain()
            .AddInfrastructureConfigurationDomain();

    public static IServiceCollection AddInfrastructureKernel(this IServiceCollection services, Action<MelomgStorageOptions>? configure = null)
    {
        var options = new MelomgStorageOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<IWorkingDirectoryProvider, WorkingDirectoryProvider>();
        services.AddSingleton<IWorkspaceFileSystem, FileSystemWorkspaceService>();
        services.AddSingleton<IIdGenerator, MonotonicTimestampIdGenerator>();
        services.AddSingleton<SqliteSettingsDatabase>();
        return services;
    }

    public static IServiceCollection AddInfrastructureDocumentsDomain(this IServiceCollection services)
    {
        services.AddSingleton<IQaOverlayStore, FileSystemQaOverlayStore>();
        services.AddSingleton<IDocumentCacheStore, DocumentCacheStore>();
        services.AddScoped<IDocumentWorkspaceRepository, SqliteDocumentWorkspaceRepository>();
        return services;
    }

    public static IServiceCollection AddInfrastructureModelsDomain(this IServiceCollection services)
    {
        services.AddSingleton<OnnxProtobufEngine>();
        services.AddSingleton<IOnnxModelInspector>(sp => sp.GetRequiredService<OnnxProtobufEngine>());
        services.AddSingleton<NativeOnnxRuntimeSessionHost>();
        services.AddSingleton<OnnxRuntimeManager>();
        services.AddSingleton<IOnnxRuntimeManager>(sp => sp.GetRequiredService<OnnxRuntimeManager>());
        services.AddSingleton<SqliteModelSettingsRepository>();
        services.AddSingleton<IModelSettingsRepository>(sp => sp.GetRequiredService<SqliteModelSettingsRepository>());
        return services;
    }

    public static IServiceCollection AddInfrastructurePdfAnalysisDomain(this IServiceCollection services)
    {
        services.AddSingleton<IPdfPageRenderer, PdfiumPageRenderer>();
        services.AddSingleton<HybridOnnxPdfIngestionEngine>();
        services.AddSingleton<IPdfIngestionEngine>(sp => sp.GetRequiredService<HybridOnnxPdfIngestionEngine>());
        services.AddSingleton<IFigureLabelDetector>(sp => sp.GetRequiredService<HybridOnnxPdfIngestionEngine>());
        services.AddSingleton<IPdfTextExtractor, PdfTextStructureExtractor>();
        services.AddSingleton<IPdfTableExtractor, PdfTableStructureExtractor>();
        services.AddSingleton<IPdfVectorExporter, PdfVectorSvgExporter>();
        services.AddSingleton<ISubPanelDetector, SubPanelDetector>();
        return services;
    }

    public static IServiceCollection AddInfrastructureExtractionDomain(this IServiceCollection services)
    {
        services.AddSingleton<IFigureContourSegmenter, OnnxSegmentationRunner>();
        services.AddSingleton<IBitmapTextBoxDetector, OnnxTextBoxDetector>();
        services.AddSingleton<PngJpegFigureExtractor>();
        services.AddSingleton<IFigureImageExtractor>(sp => sp.GetRequiredService<PngJpegFigureExtractor>());
        services.AddSingleton<IPageSnapshotExporter>(sp => sp.GetRequiredService<PngJpegFigureExtractor>());
        return services;
    }

    public static IServiceCollection AddInfrastructureConfigurationDomain(this IServiceCollection services)
    {
        services.AddSingleton<IDefaultSettingsRepository, SqliteDefaultsRepository>();
        services.AddSingleton<IControlPanelHost, HttpControlPanelHost>();
        return services;
    }
}
