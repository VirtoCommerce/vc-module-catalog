namespace VirtoCommerce.CatalogModule.MCP.Models;

// add_link of apply_virtual_catalog_changes: a category or a product of a physical catalog linked into an own category of
// the virtual catalog (into), or into its root when into is left out.
public class AddLinkChange : CatalogLinkRequest
{
    public string Into { get; set; }
}
