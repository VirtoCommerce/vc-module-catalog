using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class ResolvedCategory
{
    public Category Category { get; set; }

    public string Path { get; set; }

    public string Error { get; set; }
}
