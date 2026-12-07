using Melomg.Application.Addressing;
using Melomg.Application.UseCases.Config;
using Melomg.Application.UseCases.Diagnostics;
using Melomg.Application.UseCases.Documents;
using Melomg.Application.UseCases.Extraction;
using Melomg.Application.UseCases.Figures;
using Melomg.Application.UseCases.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Melomg.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services
            .AddScoped<AddressResolver>()
            .AddScoped<IngestPdfHandler>()
            .AddScoped<ListDocumentsHandler>()
            .AddScoped<GetTargetHandler>()
            .AddScoped<DeleteTargetHandler>()
            .AddScoped<AddManualFigureHandler>()
            .AddScoped<PatchTargetHandler>()
            .AddScoped<ListFigureMasksHandler>()
            .AddScoped<AddFigureMaskHandler>()
            .AddScoped<AutoMaskFigureLabelsHandler>()
            .AddScoped<RemoveFigureMaskHandler>()
            .AddScoped<ClearFigureMasksHandler>()
            .AddScoped<ExtractFiguresHandler>()
            .AddScoped<ExtractTextHandler>()
            .AddScoped<RenderPagesHandler>()
            .AddScoped<GetModelInfoHandler>()
            .AddScoped<SetModelHandler>()
            .AddScoped<SetModelThresholdHandler>()
            .AddScoped<ResetModelHandler>()
            .AddScoped<GetRuntimeStatusHandler>()
            .AddScoped<InstallRuntimeHandler>()
            .AddScoped<UninstallRuntimeHandler>()
            .AddScoped<GetCacheStatusHandler>()
            .AddScoped<ClearCacheHandler>()
            .AddScoped<GetDefaultsHandler>()
            .AddScoped<UpdateDefaultsHandler>()
            .AddScoped<ResetDefaultsHandler>()
            .AddScoped<GetControlPanelStateHandler>()
            .AddScoped<LintDocumentHandler>();

        return services;
    }
}
