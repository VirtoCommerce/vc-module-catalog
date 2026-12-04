using System;
using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What removing a category deletes, as the platform deletes it: its subtree, every product filed under it whatever its
// catalog, with their variations, the properties defined on it, and the links into and out of it.
public class CategoryRemovalLoss
{
    // The category first, then its subcategories.
    public IList<string> CategoryIds { get; set; } = [];

    // By the products' own catalog.
    public IDictionary<string, int> Products { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    // By their own catalog.
    public IDictionary<string, int> Variations { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    public IList<string> Properties { get; set; } = [];

    // By the catalog they are linked into, as the storefront follows a link (its target category's catalog).
    public IDictionary<string, int> LinksOut { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    // Categories linked into these, by their own catalog.
    public IDictionary<string, int> LinksIn { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    // Products linked into these categories, by their own catalog; the products stay where they are filed.
    public IDictionary<string, int> ProductLinks { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
}
