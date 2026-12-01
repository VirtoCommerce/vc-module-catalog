namespace VirtoCommerce.CatalogModule.MCP.Models;

// What a link of a virtual catalog brings in, as the agent names it: a category of a physical catalog, by its id or by its
// path in that catalog, or a product by its SKU in that catalog. catalog is the physical catalog's id or name; a path
// without it starts with the catalog: "MFD > Inkjet Printers".
public class CatalogLinkRequest
{
    public string Category { get; set; }

    public string Sku { get; set; }

    public string Catalog { get; set; }
}
