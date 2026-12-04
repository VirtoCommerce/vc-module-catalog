namespace VirtoCommerce.CatalogModule.MCP.Models;

// remove_property: the property by its name, of the category or found in the catalog; its values go with it.
public class RemovePropertyChange
{
    public string Category { get; set; }

    public string Property { get; set; }
}
