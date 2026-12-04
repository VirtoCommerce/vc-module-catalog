using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.StoreModule.Core.Model;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// A product as a store sells it, across the parts that modules register. It checks no permissions, as no service does:
// the tools give it only the products the user may work on, and check each part's permissions. storeCatalogs: the store's
// catalogs as GetStoreCatalogsAsync gave them earlier in the same call or job run, so a call works them out once; left
// out, they are worked out here. Never kept across calls: catalogs and links change.
public interface IProductSetupService
{
    // Every registered part: Catalog's own part first, then the others by name.
    IList<IProductSetupPart> GetParts();

    // The store's catalog and the physical catalogs whose products the store sells, worked out from the catalog links.
    Task<StoreCatalogs> GetStoreCatalogsAsync(Store store);

    // Each part's state of the products in the store: part name > product id > state.
    Task<IDictionary<string, IDictionary<string, object>>> GetStatesAsync(Store store, IList<string> productIds, StoreCatalogs storeCatalogs = null);

    // What keeps the products from being bought in the store, from every part that checks. A part whose check fails gives
    // one critical finding per product.
    Task<IList<McpFinding>> CheckAsync(Store store, IList<string> productIds, StoreCatalogs storeCatalogs = null);

    // The same check of the products as given, such as copies a tool changed to see what a change would leave: each one read
    // with what ProductResponseGroup reads, and the search index read for them as it holds them now.
    Task<IList<McpFinding>> CheckAsync(Store store, IList<CatalogProduct> products, StoreCatalogs storeCatalogs = null);

    // Whether a finding keeps the product from being bought.
    bool BlocksSale(McpFinding finding);

    // Each section part's plan of the rows, Catalog's part first, then the other parts on the rows it did not refuse; the
    // plans go into the rows. Nothing is saved: the rows' products are copies, which the parts change as they plan.
    Task PlanAsync(Store store, IList<ProductSetupRow> rows, StoreCatalogs storeCatalogs = null);

    // Applies the planned rows that have no errors, part by part: Catalog's part saves the products, then each other part
    // applies its sections. Catalog's part failing throws, as the parts after it work on the products it saves. A part
    // after it that fails leaves the products saved and the parts after it not applied, as Store's setup does with its
    // parts: the failure is logged, and the rows of those parts name them in PartsNotSaved.
    Task ApplyAsync(Store store, IList<ProductSetupRow> rows, StoreCatalogs storeCatalogs = null);
}
