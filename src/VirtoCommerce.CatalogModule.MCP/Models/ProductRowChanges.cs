using System.Collections.Generic;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What one row changes, as the preview shows the first examples: created or updated, and each field's change: up to 30,
// else the first 20 and how many others.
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
