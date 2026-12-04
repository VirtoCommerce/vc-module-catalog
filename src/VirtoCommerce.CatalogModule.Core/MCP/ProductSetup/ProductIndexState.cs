using System;
using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

public class ProductIndexState
{
    public bool IsIndexed { get; set; }

    public DateTime? ModifiedDate { get; set; }

    public IList<string> PriceCurrencies { get; set; } = [];
}
