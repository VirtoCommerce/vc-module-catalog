namespace VirtoCommerce.CatalogModule.MCP.Models;

// Checked through the catalog handler; the refusal names only what the request named.
public class CatalogPermissionNeed
{
    public string Permission { get; set; }

    // A category, a property, a list of dictionary values, or a placeholder with a catalog id.
    public object Resource { get; set; }

    public string Refusal { get; set; }
}
