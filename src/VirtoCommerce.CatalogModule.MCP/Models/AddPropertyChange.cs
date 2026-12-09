namespace VirtoCommerce.CatalogModule.MCP.Models;

// add_property: a property of the category (a path or an id), or of the catalog itself without one.
public class AddPropertyChange
{
    public string Category { get; set; }

    public CatalogSetupProperty Property { get; set; }
}
