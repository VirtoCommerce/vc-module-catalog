namespace VirtoCommerce.CatalogModule.MCP.Models;

// remove_link: a link out of an own category (from), else out of the root; the linked object stays where it is.
public class RemoveLinkChange : CatalogLinkRequest
{
    public string From { get; set; }
}
