using System.Collections.Generic;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What one row changes, as the preview shows the first rows: created or updated, and each field's change.
public class ProductRowChanges
{
    public int Row { get; set; }

    public string Sku { get; set; }

    // create, update or unchanged.
    public string Action { get; set; }

    public IList<McpFieldChange> Changes { get; set; } = [];
}
