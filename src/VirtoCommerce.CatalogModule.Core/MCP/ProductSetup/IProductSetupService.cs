using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.StoreModule.Core.Model;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// Checks no permissions: the tools give it only the products the user may work on. storeCatalogs: from
// GetStoreCatalogsAsync in the same call or job run, never kept across calls (catalogs and links change).
public interface IProductSetupService
{
    // Catalog's part first, then the others by name.
    IList<IProductSetupPart> GetParts();

    Task<StoreCatalogs> GetStoreCatalogsAsync(Store store);

    // Part name > product id > state.
    Task<IDictionary<string, IDictionary<string, object>>> GetStatesAsync(Store store, IList<string> productIds, StoreCatalogs storeCatalogs = null);

    // A part whose check fails gives one critical finding per product.
    Task<IList<McpFinding>> CheckAsync(Store store, IList<string> productIds, StoreCatalogs storeCatalogs = null);

    // The same check of the products as given, such as changed copies, each read with ProductResponseGroup.
    Task<IList<McpFinding>> CheckAsync(Store store, IList<CatalogProduct> products, StoreCatalogs storeCatalogs = null);

    bool BlocksSale(McpFinding finding);

    // Nothing is saved: the parts change the rows' product copies; the other parts skip a row Catalog's part refuses.
    Task PlanAsync(Store store, IList<ProductSetupRow> rows, StoreCatalogs storeCatalogs = null);

    // Catalog's part failing throws, as the other parts work on the products it saves. A later part that fails is
    // logged, and it and the parts after it are named in the rows' PartsNotSaved, as Store's setup does.
    Task ApplyAsync(Store store, IList<ProductSetupRow> rows, StoreCatalogs storeCatalogs = null);
}
