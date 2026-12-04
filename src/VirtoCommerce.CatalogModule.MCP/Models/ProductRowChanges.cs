using System.Collections.Generic;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class ProductRowChanges
{
    public int Row { get; set; }

    public string Sku { get; set; }

    // create, update or unchanged.
    public string Action { get; set; }

    public IList<McpFieldChange> Changes { get; set; } = [];

    // The changes not listed; null when every one is.
    public int? MoreChanges { get; set; }
}
