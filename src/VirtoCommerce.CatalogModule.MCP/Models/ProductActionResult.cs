using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The result of the job of delete_products, take_products_off_sale or put_products_on_sale, which get_job_status returns:
// the counts, and the refused and failed products, each list beside its count and named by their places in the call.
// get_job_status shows a long list shortened, its first 20 with the count. The counts of the other actions are left out.
public class ProductActionResult
{
    public int ProductCount { get; set; }

    public int? DeletedCount { get; set; }

    public int? VariationsDeletedCount { get; set; }

    public int? ChangedCount { get; set; }

    public int? UnchangedCount { get; set; }

    public int RefusedCount { get; set; }

    public int FailedCount { get; set; }

    public IList<ProductRowNote> Refused { get; set; } = [];

    public IList<ProductRowNote> Failed { get; set; } = [];

    public string Storefront { get; set; }
}
