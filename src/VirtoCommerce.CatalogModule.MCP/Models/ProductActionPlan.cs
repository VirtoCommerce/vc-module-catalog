using System;
using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The plan of an action on named products (ProductActionPlanner): the rows, each a product of the call or the reason it is
// refused, and the variations of the planned products that the call does not name.
public class ProductActionPlan
{
    public IList<ProductSetupRow> Rows { get; set; } = [];

    // Variation ids by product id.
    public IDictionary<string, IList<string>> Variations { get; set; } = new Dictionary<string, IList<string>>(StringComparer.OrdinalIgnoreCase);
}
