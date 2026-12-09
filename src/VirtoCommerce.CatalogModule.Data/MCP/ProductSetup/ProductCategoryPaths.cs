using System;
using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.CatalogModule.Core.Extensions;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Outlines;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// One rule for every product tool: the path in the store's catalog, else in the product's own, as a product linked
// into the store catalog's root has none there. A catalog whose categories the user may not read shows no path.
public class ProductCategoryPaths
{
    public const string PathSeparator = " > ";

    // readableCatalogIds: null when no user limits them, as for the product setup's own use.
    public virtual string GetPath(CatalogProduct product, string storeCatalogId, IList<string> readableCatalogIds = null)
    {
        ArgumentNullException.ThrowIfNull(product);

        return GetPathInCatalog(product, storeCatalogId, readableCatalogIds) ?? GetPathInCatalog(product, product.CatalogId, readableCatalogIds);
    }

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

    protected virtual Outline GetOutline(CatalogProduct product, string catalogId)
    {
        return !string.IsNullOrEmpty(catalogId) && (product.Outlines ?? []).TryGetOutlineForCatalog(catalogId, out var outline) ? outline : null;
    }

    protected virtual string GetPath(Outline outline)
    {
        var items = (outline.Items ?? []).Where(x => !x.IsCatalog()).ToList();

        return items.Count < 2 ? null : string.Join(PathSeparator, items.Take(items.Count - 1).Select(x => x.Name));
    }
}
