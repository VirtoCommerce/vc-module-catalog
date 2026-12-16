using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The counts of the other actions are left out.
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
