namespace VirtoCommerce.CatalogModule.MCP.Models;

// add_category: a new category under parent (a path or an id), or at the catalog's root without one.
public class AddCategoryChange
{
    public string Parent { get; set; }

    public string Name { get; set; }
}
