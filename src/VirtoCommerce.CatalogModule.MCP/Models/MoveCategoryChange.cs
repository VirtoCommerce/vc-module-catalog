namespace VirtoCommerce.CatalogModule.MCP.Models;

// move_category: the category (a path or an id) goes under parent, or to the root without one, with what is under it.
public class MoveCategoryChange
{
    public string Category { get; set; }

    public string Parent { get; set; }
}
