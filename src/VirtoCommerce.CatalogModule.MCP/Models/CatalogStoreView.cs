using System;
using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// A store as one user sees its catalogs (CatalogAccess.GetStoreViewAsync): every list and figure of the store's products
// covers the catalogs the user may read products of.
public class CatalogStoreView
{
    public Store Store { get; set; }

    // The store's catalog, physical or virtual.
    public Catalog StoreCatalog { get; set; }

    // The store's catalogs as the call worked them out, once: the product setup and the other views of the store in the
    // same call or job run take them instead of working them out again.
    public StoreCatalogs StoreCatalogs { get; set; }

    // The physical catalogs whose products the store sells and the user may read.
    public IList<Catalog> ReadableCatalogs { get; set; } = [];

    // The ids of the physical catalogs whose products the store sells and the user may not read. Never named or counted
    // in an answer; the search index queries exclude their products.
    public IList<string> OtherCatalogIds { get; set; } = [];

    // The store sells products of catalogs the user may not read.
    public bool HasOtherCatalogs => OtherCatalogIds.Count > 0;

    // The ids of the store's catalog and of ReadableCatalogs whose categories the user may read, as the catalog tree checks a
    // category: a product's category path is shown only in one of them (ProductCategoryPaths).
    public IList<string> CategoryReadableCatalogIds { get; set; } = [];

    // Index figures over the readable catalogs are exact: no product of a readable catalog is also linked into a catalog
    // the user may not read, which the index queries would leave out.
    public bool IndexFiguresExact { get; set; } = true;

    // The categories product rows named, by path or id, as ProductRowResolver resolved them for the view's user: the
    // batches of a job run take them instead of walking the tree again, as they take the store's catalogs. A view serves
    // one call or one job run, and in it one kind of run, a dry run or an approved one, whose wording its refusals keep.
    public IDictionary<string, ResolvedCategory> ResolvedCategories { get; set; } = new Dictionary<string, ResolvedCategory>(StringComparer.OrdinalIgnoreCase);
}
