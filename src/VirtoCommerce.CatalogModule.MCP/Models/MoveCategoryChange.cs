namespace VirtoCommerce.CatalogModule.MCP.Models;

// move_category: the category (a path or an id) goes under parent, or to the catalog's root without one, with its
// subcategories and products.
public class MoveCategoryChange
{
    public string Category { get; set; }

    public string Parent { get; set; }
}
