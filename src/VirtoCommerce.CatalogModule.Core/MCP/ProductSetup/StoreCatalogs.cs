using System;
using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// The store's own catalog, physical or virtual, and the physical catalogs whose products it sells: every catalog that
// links categories or products into it, or into one of those, at any depth. All copies.
public class StoreCatalogs
{
    // Null when the store has no catalog or its catalog was not found.
    public Catalog StoreCatalog { get; set; }

    public IList<Catalog> Catalogs { get; set; } = [];

    // By catalog id, the physical catalogs that link into it. An index count filtered by the catalogs a user may read
    // is exact only when no readable catalog holds a link from another one.
    public IDictionary<string, IList<string>> LinkedFrom { get; set; } = new Dictionary<string, IList<string>>(StringComparer.OrdinalIgnoreCase);
}
