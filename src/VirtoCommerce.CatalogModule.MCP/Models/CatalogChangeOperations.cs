namespace VirtoCommerce.CatalogModule.MCP.Models;

// The operations of apply_catalog_changes, which setup_catalog plans too, and those of the virtual catalog tools.
public static class CatalogChangeOperations
{
    // create_virtual_catalog: the catalog itself, before its categories and links.
    public const string CreateCatalog = "create_catalog";
    public const string AddLink = "add_link";
    public const string RemoveLink = "remove_link";

    public const string AddCategory = "add_category";
    public const string RenameCategory = "rename_category";
    public const string MoveCategory = "move_category";
    public const string RemoveCategory = "remove_category";
    public const string AddProperty = "add_property";
    public const string ChangeProperty = "change_property";
    public const string RemoveProperty = "remove_property";
}
