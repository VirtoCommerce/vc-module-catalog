using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class ProductFinding : McpFinding
{
    public string Sku { get; set; }

    public bool BlocksSale { get; set; }
}
