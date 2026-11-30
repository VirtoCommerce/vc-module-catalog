using System.Collections.Generic;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// A product a preview names: its place in the call, its SKU and name, the flags the action changes, and the variations it
// has that the call does not name (a deletion takes them with it; a change of state leaves them as they are).
public class ProductActionRow
{
    public int Row { get; set; }

    public string Sku { get; set; }

    public string Name { get; set; }

    // Null for a deletion.
    public IList<McpFieldChange> Changes { get; set; }

    // Null when the product has none.
    public int? VariationCount { get; set; }
}
