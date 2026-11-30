using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// A row's category as ProductRowResolver found it: the physical category, its path in the store's tree, or why it was
// not found.
public class ResolvedCategory
{
    public Category Category { get; set; }

    public string Path { get; set; }

    public string Error { get; set; }
}
