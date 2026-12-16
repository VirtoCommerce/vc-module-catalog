using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

namespace VirtoCommerce.CatalogModule.Core.Extensions;

public static class ProductSetupServiceCollectionExtensions
{
    // A part's name is its key: a part registered later with the same name replaces it, so a module overrides another
    // module's part by registering a subclass.
    public static IServiceCollection AddProductSetupPart<TPart>(this IServiceCollection services)
        where TPart : class, IProductSetupPart
    {
        services.AddTransient<IProductSetupPart, TPart>();
        return services;
    }
}
