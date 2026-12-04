using System;
using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What removing a category deletes, as the platform deletes it: its subtree, every product filed under it whatever its
// catalog, with their variations, the properties defined on it, and the links into and out of it. Each figure is counted
// by an indexed key, so its cost grows with the subtree, not the catalog.
public class CategoryRemovalLoss
{
    // The category and its subcategories, the category first.
    public IList<string> CategoryIds { get; set; } = [];

    // The products filed under them, by the products' own catalog.
    public IDictionary<string, int> Products { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    // The variations that go with them, by their own catalog.
    public IDictionary<string, int> Variations { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    // The names of the properties defined on these categories.
    public IList<string> Properties { get; set; } = [];

    // These categories linked into other catalogs, by the catalog they are linked into, as the storefront follows a link:
    // its target category's catalog, or its target catalog for a link into a catalog's root.
    public IDictionary<string, int> LinksOut { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    // Categories linked into these categories, by their own catalog.
    public IDictionary<string, int> LinksIn { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    // Products linked into these categories, by their own catalog; the products stay where they are filed.
    public IDictionary<string, int> ProductLinks { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
}
