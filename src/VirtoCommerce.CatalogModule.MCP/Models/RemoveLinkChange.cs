namespace VirtoCommerce.CatalogModule.MCP.Models;

// remove_link of apply_virtual_catalog_changes: a link out of an own category of the virtual catalog (from), or out of its
// root when from is left out. The linked category or product stays where it is.
public class RemoveLinkChange : CatalogLinkRequest
{
    public string From { get; set; }
}
