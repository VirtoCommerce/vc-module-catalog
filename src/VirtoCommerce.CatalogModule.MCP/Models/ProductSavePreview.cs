using System.Collections.Generic;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class ProductSavePreview : McpChangePreview
{
    public string Summary { get; set; }

    public int RowCount { get; set; }

    public int CreateCount { get; set; }

    public int UpdateCount { get; set; }

    public int UnchangedCount { get; set; }

    public int RefusedCount { get; set; }

    // Image names the rows give; the job links those whose files were uploaded.
    public int ImageCount { get; set; }

    public IList<ProductRowChanges> Rows { get; set; }

    public string SoldBy { get; set; }

    public string Storefront { get; set; }

    public string NextStep { get; set; }
}
