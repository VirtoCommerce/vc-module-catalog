namespace VirtoCommerce.CatalogModule.MCP.Models;

// rename_category: the category (a path or an id) gets a new name.
public class RenameCategoryChange
{
    public string Category { get; set; }

    public string Name { get; set; }
}
