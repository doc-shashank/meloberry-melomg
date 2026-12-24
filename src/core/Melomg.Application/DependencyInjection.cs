using Melomg.Application.Configuration;
using Melomg.Application.Documents;
using Melomg.Application.Extraction;
using Melomg.Application.Models;
using Melomg.Application.Orchestration;
using Microsoft.Extensions.DependencyInjection;

namespace Melomg.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services) =>
        services
            .AddKernel()
            .AddDocumentsDomain()
            .AddModelsDomain()
            .AddExtractionDomain()
            .AddConfigurationDomain()
            .AddOrchestration();

    public static IServiceCollection AddKernel(this IServiceCollection services) => services;

    public static IServiceCollection AddDocumentsDomain(this IServiceCollection services) =>
        services
            .AddScoped<AddressResolver>()
            .AddScoped<ListDocumentsHandler>()
            .AddScoped<DeleteTargetHandler>()
            .AddScoped<AddManualFigureHandler>()
            .AddScoped<PatchTargetHandler>()
            .AddScoped<AddFigureMaskHandler>()
            .AddScoped<RemoveFigureMaskHandler>()
            .AddScoped<ClearFigureMasksHandler>()
            .AddScoped<GetCacheStatusHandler>()
            .AddScoped<ClearCacheHandler>();

    public static IServiceCollection AddModelsDomain(this IServiceCollection services) =>
        services
            .AddScoped<GetModelInfoHandler>()
            .AddScoped<SetModelHandler>()
            .AddScoped<SetModelThresholdHandler>()
            .AddScoped<ResetModelHandler>()
            .AddScoped<GetRuntimeStatusHandler>()
            .AddScoped<InstallRuntimeHandler>()
            .AddScoped<UninstallRuntimeHandler>();

    public static IServiceCollection AddExtractionDomain(this IServiceCollection services) =>
        services
            .AddScoped<RenderPagesHandler>();

    public static IServiceCollection AddConfigurationDomain(this IServiceCollection services) =>
        services
            .AddScoped<GetDefaultsHandler>()
            .AddScoped<UpdateDefaultsHandler>()
            .AddScoped<ResetDefaultsHandler>()
            .AddScoped<GetControlPanelStateHandler>();

    public static IServiceCollection AddOrchestration(this IServiceCollection services) =>
        services
            .AddScoped<IngestPdfHandler>()
            .AddScoped<GetTargetHandler>()
            .AddScoped<ListFigureMasksHandler>()
            .AddScoped<AutoMaskFigureLabelsHandler>()
            .AddScoped<ExtractFiguresHandler>()
            .AddScoped<ExtractTextHandler>()
            .AddScoped<BundleDocumentHandler>()
            .AddScoped<LintDocumentHandler>();
}
