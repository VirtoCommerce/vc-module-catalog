using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class CatalogLinkSource
{
    public Catalog Catalog { get; set; }

    public Category Category { get; set; }

    public CatalogProduct Product { get; set; }

    public string Label { get; set; }

    public string ObjectType => Category != null ? nameof(Category) : nameof(CatalogProduct);

    public string ObjectId => Category?.Id ?? Product?.Id;
}
