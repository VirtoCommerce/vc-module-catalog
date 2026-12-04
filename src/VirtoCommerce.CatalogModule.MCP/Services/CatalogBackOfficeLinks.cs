using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.MCP.Core.Services;

namespace VirtoCommerce.CatalogModule.MCP.Services;

public class CatalogBackOfficeLinks(IMcpLinkResolver linkResolver)
{
    // The Catalog screen takes no catalog or product id, so the link opens the list of catalogs.
    public const string CatalogRoute = "/#!/workspace/catalog";

    // Null outside an MCP request and when the scope has no public origin.
    public virtual Task<string> GetCatalogLinkAsync()
    {
        return linkResolver.GetLinkAsync(CatalogRoute);
    }

    public virtual Task<string> GetSearchIndexLinkAsync()
    {
        return linkResolver.GetLinkAsync(ProductIndexingTexts.SearchIndexRoute);
    }
}
