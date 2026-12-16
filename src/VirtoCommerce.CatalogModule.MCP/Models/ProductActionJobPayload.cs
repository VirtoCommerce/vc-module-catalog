using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// Skus only when the tool ran without a change, as a test calls it: an approved change keeps them.
public class ProductActionJobPayload : ProductJobPayload
{
    public string Action { get; set; }

    public string Mode { get; set; }

    public IList<string> Skus { get; set; }
}
