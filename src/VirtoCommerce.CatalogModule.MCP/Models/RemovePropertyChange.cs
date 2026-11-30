namespace VirtoCommerce.CatalogModule.MCP.Models;

// remove_property: the property named by its name, of the category (a path or an id) or, without one, found in the
// catalog by its name; its values go with it.
public class RemovePropertyChange
{
    public string Category { get; set; }

    public string Property { get; set; }
}
