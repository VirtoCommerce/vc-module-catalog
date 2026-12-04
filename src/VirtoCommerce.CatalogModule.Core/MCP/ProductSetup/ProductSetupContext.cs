using System;
using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Model;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// Everything in it is a copy, never a cached instance, so a part may change it.
public class ProductSetupContext
{
    public Store Store { get; set; }

    public Catalog StoreCatalog { get; set; }

    // The physical catalogs whose products the store sells.
    public IList<Catalog> Catalogs { get; set; } = [];

    public IList<CatalogProduct> Products { get; set; } = [];

    // By product id; null when the index could not be read.
    public IDictionary<string, ProductIndexState> Index { get; set; } = new Dictionary<string, ProductIndexState>(StringComparer.OrdinalIgnoreCase);
}
