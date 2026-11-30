namespace VirtoCommerce.CatalogModule.MCP.Models;

// A permission a planned change needs on an object, checked through the catalog handler for the user of the call; the
// refusal names only what the request named.
public class CatalogPermissionNeed
{
    public string Permission { get; set; }

    // A category, a property, a list of dictionary values, or an object with the catalog id of products to delete.
    public object Resource { get; set; }

    public string Refusal { get; set; }
}
