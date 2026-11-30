using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The result of the job of save_products, which get_job_status returns: the counts, and every refused or failed row and
// every image not found, named by the rows of the call.
public class ProductSaveResult
{
    public int RowCount { get; set; }

    public int CreatedCount { get; set; }

    public int UpdatedCount { get; set; }

    public int UnchangedCount { get; set; }

    public int RefusedCount { get; set; }

    public int FailedCount { get; set; }

    public int ImagesLinkedCount { get; set; }

    public int ImagesMissingCount { get; set; }

    public IList<ProductRowNote> Refused { get; set; } = [];

    public IList<ProductRowNote> Failed { get; set; } = [];

    public IList<ProductRowNote> ImagesMissing { get; set; } = [];

    public string Index { get; set; }

    public string Storefront { get; set; }
}
