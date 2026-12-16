namespace VirtoCommerce.CatalogModule.MCP.Models;

// A category by its id or path, or a product by its SKU; catalog is an id or a name, and a path without it starts with
// the catalog: "MFD > Inkjet Printers".
public class CatalogLinkRequest
{
    public string Category { get; set; }

    public string Sku { get; set; }

    public string Catalog { get; set; }
}
