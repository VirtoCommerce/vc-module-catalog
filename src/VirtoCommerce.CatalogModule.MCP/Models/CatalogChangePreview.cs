using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The same shape answers the dry run and the applied change.
public class CatalogChangePreview : McpChangePreview
{
    public string Summary { get; set; }

    public string SoldBy { get; set; }

    // When the storefront shows the change.
    public string Storefront { get; set; }

    public string BackOffice { get; set; }

    public string NextStep { get; set; }
}
