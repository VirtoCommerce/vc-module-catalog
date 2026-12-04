using System;
using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// A store as one user sees it: every list and figure of its products covers only the catalogs the user may read.
public class CatalogStoreView
{
    public Store Store { get; set; }

    public Catalog StoreCatalog { get; set; }

    // Worked out once per call or job run: the product setup and the other views of the store take them.
    public StoreCatalogs StoreCatalogs { get; set; }

    public IList<Catalog> ReadableCatalogs { get; set; } = [];

    // Catalogs the user may not read: never named or counted in an answer; the index queries exclude their products.
    public IList<string> OtherCatalogIds { get; set; } = [];

    public bool HasOtherCatalogs => OtherCatalogIds.Count > 0;

    // Catalogs whose categories the user may read: a product's category path is shown only in one of them.
    public IList<string> CategoryReadableCatalogIds { get; set; } = [];

    // False when products of a readable catalog are linked into an unreadable one, which the index queries leave out.
    public bool IndexFiguresExact { get; set; } = true;

    // Cached for the view's user, so a job's batches do not walk the tree again. A view serves one kind of run, dry or
    // approved, whose wording the cached refusals keep.
    public IDictionary<string, ResolvedCategory> ResolvedCategories { get; set; } = new Dictionary<string, ResolvedCategory>(StringComparer.OrdinalIgnoreCase);
}
