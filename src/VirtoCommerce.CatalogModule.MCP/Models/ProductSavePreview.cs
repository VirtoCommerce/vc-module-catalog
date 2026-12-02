using System.Collections.Generic;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The preview of save_products, which the approver reviews: the rows counted, the summary with the products by category
// (the first warning), examples of the changed products in the table (Changes), the refused rows with their reasons
// (warnings), the field changes of the first examples, the stores the change reaches and what happens after approval.
public class ProductSavePreview : McpChangePreview
{
    public string Summary { get; set; }

    public int RowCount { get; set; }

    public int CreateCount { get; set; }

    public int UpdateCount { get; set; }

    public int UnchangedCount { get; set; }

    public int RefusedCount { get; set; }

    // The image names the rows give, linked by the job when the files are uploaded.
    public int ImageCount { get; set; }

    // The field changes of the first examples, with long texts cut.
    public IList<ProductRowChanges> Rows { get; set; }

    public string SoldBy { get; set; }

    public string Storefront { get; set; }

    public string NextStep { get; set; }
}
