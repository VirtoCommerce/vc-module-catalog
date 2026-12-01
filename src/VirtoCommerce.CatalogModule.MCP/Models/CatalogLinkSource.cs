using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What a link brings into a virtual catalog, as CatalogLinkPlanner found it: a category or a product of a physical catalog
// the user may read, and how answers name it.
public class CatalogLinkSource
{
    // The physical catalog the category or product belongs to.
    public Catalog Catalog { get; set; }

    public Category Category { get; set; }

    public CatalogProduct Product { get; set; }

    // "category 'Printers > Inkjet Printers' of catalog 'MFD'", or "product 'HP-M404DN' of catalog 'MFD'".
    public string Label { get; set; }

    public string ObjectType => Category != null ? nameof(Category) : nameof(CatalogProduct);

    public string ObjectId => Category?.Id ?? Product?.Id;
}
