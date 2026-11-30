using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The preview of setup_catalog and apply_catalog_changes, in one McpChangePreview: Agent approvals shows its object, its
// changes ("category 'Printers > Laser'") and its warnings. The same shape answers the dry run and the applied change.
public class CatalogChangePreview : McpChangePreview
{
    // What the call creates, changes and removes, counted.
    public string Summary { get; set; }

    // The stores that sell from the catalog, which the change reaches.
    public string SoldBy { get; set; }

    // When the storefront shows the change.
    public string Storefront { get; set; }

    public string BackOffice { get; set; }

    public string NextStep { get; set; }
}
