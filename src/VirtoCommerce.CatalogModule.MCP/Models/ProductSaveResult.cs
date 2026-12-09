using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class ProductSaveResult
{
    public int RowCount { get; set; }

    public int CreatedCount { get; set; }

    public int UpdatedCount { get; set; }

    public int UnchangedCount { get; set; }

    public int RefusedCount { get; set; }

    public int FailedCount { get; set; }

    // Created and updated rows of which a part, such as the price, was not saved.
    public int PartlySavedCount { get; set; }

    public int ImagesLinkedCount { get; set; }

    public int ImagesMissingCount { get; set; }

    public int WarningsCount { get; set; }

    public IList<ProductRowNote> Refused { get; set; } = [];

    public IList<ProductRowNote> Failed { get; set; } = [];

    public IList<ProductRowNote> PartlySaved { get; set; } = [];

    public IList<ProductRowNote> ImagesMissing { get; set; } = [];

    public IList<ProductRowNote> Warnings { get; set; } = [];

    public string Index { get; set; }

    public string Storefront { get; set; }
}
