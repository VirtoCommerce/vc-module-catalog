namespace VirtoCommerce.CatalogModule.MCP.Models;

public class CatalogChangeRequest
{
    // From 1.
    public int Number { get; set; }

    public string Operation { get; set; }

    // The fields, of the operation's type (AddCategoryChange, ...).
    public object Payload { get; set; }
}
