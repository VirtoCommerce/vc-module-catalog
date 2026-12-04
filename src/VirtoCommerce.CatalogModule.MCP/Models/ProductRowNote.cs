namespace VirtoCommerce.CatalogModule.MCP.Models;

// A row an answer names, with the reason: a refused, failed or partly saved row, an image of a row that was not uploaded,
// or a warning about a row.
public class ProductRowNote
{
    public int Row { get; set; }

    public string Sku { get; set; }

    public string Reason { get; set; }
}
