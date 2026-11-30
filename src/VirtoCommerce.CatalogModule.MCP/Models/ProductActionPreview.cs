using System.Collections.Generic;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The preview of delete_products, take_products_off_sale and put_products_on_sale, which the approver reviews: the
// products counted, the first refused ones with their reasons, the first ones the action changes, the stores the change
// reaches and what happens after approval. The counts of the other actions are left out.
public class ProductActionPreview : McpChangePreview
{
    public string Summary { get; set; }

    // The products the call names.
    public int ProductCount { get; set; }

    // A deletion: the products deleted, and their variations that the call does not name.
    public int? DeleteCount { get; set; }

    public int? VariationCount { get; set; }

    // A change of state: the products changed, and the ones that are so already.
    public int? ChangeCount { get; set; }

    public int? UnchangedCount { get; set; }

    public int RefusedCount { get; set; }

    public IList<ProductRowNote> Refused { get; set; }

    public IList<ProductActionRow> Products { get; set; }

    public string SoldBy { get; set; }

    public string Storefront { get; set; }

    public string NextStep { get; set; }
}
