namespace VirtoCommerce.CatalogModule.MCP.Models;

// add_link: a category or product of a physical catalog linked into an own category (into), else into the root.
public class AddLinkChange : CatalogLinkRequest
{
    public string Into { get; set; }
}
