using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class CatalogTreeNode
{
    public Category Category { get; set; }

    public string Path { get; set; }

    // From the browsed catalog, first, down to the category: its outline there.
    public IList<string> OutlineIds { get; set; } = [];

    public bool IsLinked { get; set; }

    // As the search index keeps it, in lower case.
    public string Outline => string.Join("/", OutlineIds).ToLowerInvariant();
}
