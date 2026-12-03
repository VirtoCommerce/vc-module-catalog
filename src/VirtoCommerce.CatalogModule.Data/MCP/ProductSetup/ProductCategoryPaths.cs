using System;
using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.CatalogModule.Core.Extensions;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Outlines;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// A product's category path, built one way for every answer of the product tools: "Printers > Laser", the categories
// between a catalog and the product in the product's outline in that catalog, found with the platform's outline helpers.
// A product shows the path get_product shows: in the store's catalog, as the store's customers browse to it, else in its
// own catalog, as a product linked into the store catalog's root has no category there. One rule with the catalog tree: a
// path in a catalog whose categories the user may not read is not shown, and the other catalog's path stands in for it.
public class ProductCategoryPaths
{
    public const string PathSeparator = " > ";

    // The product's path as get_product shows it; null when it has a category in neither catalog. readableCatalogIds: the
    // catalogs whose categories the user may read (CatalogStoreView.CategoryReadableCatalogIds); null when no user limits
    // them, as for the product setup's own use.
    public virtual string GetPath(CatalogProduct product, string storeCatalogId, IList<string> readableCatalogIds = null)
    {
        ArgumentNullException.ThrowIfNull(product);

        return GetPathInCatalog(product, storeCatalogId, readableCatalogIds) ?? GetPathInCatalog(product, product.CatalogId, readableCatalogIds);
    }

    // The product's path in the catalog; null at the catalog's root, when no outline of the product is in it, or when the
    // catalog is not among readableCatalogIds.
    public virtual string GetPathInCatalog(CatalogProduct product, string catalogId, IList<string> readableCatalogIds = null)
    {
        ArgumentNullException.ThrowIfNull(product);

        if (readableCatalogIds != null && !readableCatalogIds.ContainsIgnoreCase(catalogId))
        {
            return null;
        }

        var outline = GetOutline(product, catalogId);

        return outline == null ? null : GetPath(outline);
    }

    // The product's first outline in the catalog, as the platform finds one (OutlineExtensions).
    protected virtual Outline GetOutline(CatalogProduct product, string catalogId)
    {
        return !string.IsNullOrEmpty(catalogId) && (product.Outlines ?? []).TryGetOutlineForCatalog(catalogId, out var outline) ? outline : null;
    }

    // The outline's categories: its items after the catalog, without the product, which comes last.
    protected virtual string GetPath(Outline outline)
    {
        var items = (outline.Items ?? []).Where(x => !x.IsCatalog()).ToList();

        return items.Count < 2 ? null : string.Join(PathSeparator, items.Take(items.Count - 1).Select(x => x.Name));
    }
}
