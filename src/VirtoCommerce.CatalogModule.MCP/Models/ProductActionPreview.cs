using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The counts of the other actions are left out.
public class ProductActionPreview : McpChangePreview
{
    public string Summary { get; set; }

    public int ProductCount { get; set; }

    // A deletion: the products deleted, and their variations that the call does not name.
    public int? DeleteCount { get; set; }

    public int? VariationCount { get; set; }

    // A change of state: the products changed, and the ones that are so already.
    public int? ChangeCount { get; set; }

    public int? UnchangedCount { get; set; }

    public int RefusedCount { get; set; }

    public string SoldBy { get; set; }

    public string Storefront { get; set; }

    public string NextStep { get; set; }
}
