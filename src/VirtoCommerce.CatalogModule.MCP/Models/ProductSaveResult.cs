using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The result of the job of save_products, which get_job_status returns: the counts, and the rows the job refused, failed,
// saved only in part or warned about and the images it did not find, each list beside its count and named by the rows
// of the call. get_job_status shows a long list shortened, its first 20 with the count.
public class ProductSaveResult
{
    public int RowCount { get; set; }

    public int CreatedCount { get; set; }

    public int UpdatedCount { get; set; }

    public int UnchangedCount { get; set; }

    public int RefusedCount { get; set; }

    public int FailedCount { get; set; }

    // Created and updated rows of which a part was not saved, such as their price; PartlySaved says what for each one.
    public int PartlySavedCount { get; set; }

    public int ImagesLinkedCount { get; set; }

    public int ImagesMissingCount { get; set; }

    public int WarningsCount { get; set; }

    public IList<ProductRowNote> Refused { get; set; } = [];

    public IList<ProductRowNote> Failed { get; set; } = [];

    public IList<ProductRowNote> PartlySaved { get; set; } = [];

    public IList<ProductRowNote> ImagesMissing { get; set; } = [];

    // What saving the rows found worth a warning, other than the images not found.
    public IList<ProductRowNote> Warnings { get; set; } = [];

    public string Index { get; set; }

    public string Storefront { get; set; }
}
