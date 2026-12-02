using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CatalogModule.MCP.Jobs;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.Platform.Core.Jobs;

namespace VirtoCommerce.CatalogModule.MCP;

public static class CatalogMcpServiceCollectionExtensions
{
    // The services the catalog manager tools use. The tools themselves are added by AddMcpCapabilities.
    public static IServiceCollection AddCatalogMcpServices(this IServiceCollection services)
    {
        services.AddTransient<CatalogAccess>();
        services.AddTransient<CatalogBackOfficeLinks>();
        services.AddTransient<CatalogChangeApplier>();
        services.AddTransient<CatalogChangePlanner>();
        services.AddTransient<CatalogDraftTree>();
        services.AddTransient<CatalogLinkPlanner>();
        services.AddTransient<CatalogReach>();
        services.AddTransient<CatalogRemovalCounter>();
        services.AddTransient<CatalogTree>();
        services.AddTransient<ProductActionPlanner>();
        services.AddTransient<ProductChangeExamples>();
        services.AddTransient<ProductFindingRows>();
        services.AddTransient<ProductImageUploads>();
        services.AddTransient<ProductRowReader>();
        services.AddTransient<ProductRowResolver>();
        services.AddTransient<ProductSavePlanner>();
        services.AddTransient<ProductVariations>();
        services.AddTransient<JobUserPrincipals>();
        // The jobs of the tools run only as the MCP module dispatches them, never on demand by name.
        services.AddBackgroundJob<ProductActionJob>(triggerable: false);
        services.AddBackgroundJob<ProductSaveJob>(triggerable: false);
        services.AddTransient<StoreProductIndex>();
        services.AddTransient<StoreProducts>();

        return services;
    }
}
