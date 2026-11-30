namespace VirtoCommerce.CatalogModule.MCP.Models;

// The operations of apply_catalog_changes, which setup_catalog plans too.
public static class CatalogChangeOperations
{
    public const string AddCategory = "add_category";
    public const string RenameCategory = "rename_category";
    public const string MoveCategory = "move_category";
    public const string RemoveCategory = "remove_category";
    public const string AddProperty = "add_property";
    public const string ChangeProperty = "change_property";
    public const string RemoveProperty = "remove_property";
}
