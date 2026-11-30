namespace VirtoCommerce.CatalogModule.MCP.Models;

// One change of apply_catalog_changes as it was read: its place in the request, its operation and its fields.
public class CatalogChangeRequest
{
    // From 1.
    public int Number { get; set; }

    // add_category, rename_category, move_category, remove_category, add_property, change_property, remove_property.
    public string Operation { get; set; }

    // The fields, of the operation's type (AddCategoryChange, ...).
    public object Payload { get; set; }
}
