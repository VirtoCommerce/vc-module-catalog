namespace VirtoCommerce.CatalogModule.MCP.Models;

// A row an answer names: a refused or failed row with its reason, or an image of a row that was not uploaded.
public class ProductRowNote
{
    public int Row { get; set; }

    public string Sku { get; set; }

    public string Reason { get; set; }
}
