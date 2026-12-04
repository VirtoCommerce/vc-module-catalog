using System;
using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class ProductActionPlan
{
    public IList<ProductSetupRow> Rows { get; set; } = [];

    // Variation ids by product id: the variations of the planned products that the call does not name.
    public IDictionary<string, IList<string>> Variations { get; set; } = new Dictionary<string, IList<string>>(StringComparer.OrdinalIgnoreCase);
}
