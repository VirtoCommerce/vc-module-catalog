using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ModelContextProtocol;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The rows of save_products resolved for a user in a store: the product each SKU names in the catalogs the user may read
// (a copy), or a new product in the row's category; the category an existing product moves to; the parent of a
// variation; and the product permission each row needs on its own catalog, checked for the user. A row that cannot be
// resolved is refused with the reason; the other rows go on.
public class ProductRowResolver(CatalogAccess access, CatalogTree tree, StoreProducts storeProducts, ICategoryService categoryService,
    ProductCategoryPaths categoryPaths)
{
    // The SKUs one product search looks up.
    public const int SkuBatchSize = 500;

    // What a row's category is read with: its properties, inherited ones included, which a new product takes.
    public const string CategoryResponseGroup = "Info,WithProperties,WithParents";

    // isApprovedRun: the answer is kept for the requester, so a refusal names no catalog the row does not name.
    public virtual async Task ResolveAsync(ClaimsPrincipal user, CatalogStoreView view, IList<ProductSetupRow> rows, bool isApprovedRun)
    {
        RefuseRepeatedSkus(rows);

        var products = await FindProductsAsync(user, view, rows);

        foreach (var row in rows.Where(x => !x.IsRefused))
        {
            var section = GetSection(row);
            products.TryGetValue(row.Sku, out var found);

            if (found?.Count > 1)
            {
                row.Errors.Add(isApprovedRun
                    ? $"SKU '{row.Sku}' is in two catalogs of the store: a row names one product."
                    : $"SKU '{row.Sku}' is in catalogs {string.Join(" and ", found.Select(x => $"'{GetCatalogName(view, x.CatalogId)}'"))} of the store: a row names one product.");
                continue;
            }

            // Each category once for the view, as the batches of a job run share it.
            var category = string.IsNullOrWhiteSpace(section.Category)
                ? null
                : await ResolveCategoryAsync(user, view, section.Category.Trim(), view.ResolvedCategories, isApprovedRun);
            if (category?.Error != null)
            {
                row.Errors.Add(category.Error);
                continue;
            }

            if (found?.Count == 1)
            {
                ResolveExisting(row, found[0], category);
                // The product's path as get_product shows it to the user, for the answers about a move.
                row.CurrentCategoryPath = categoryPaths.GetPath(row.Product, view.StoreCatalog.Id, view.CategoryReadableCatalogIds);
            }
            else
            {
                ResolveNew(row, section, category);
            }
        }

        ResolveParents(rows, products);
        await CheckPermissionsAsync(user, rows, isApprovedRun);
    }

    // A row whose parent row is refused is refused with it, as its parent will not be saved.
    public virtual void RefuseVariationsOfRefusedParents(IList<ProductSetupRow> rows)
    {
        var refused = rows.Where(x => x.IsRefused && !string.IsNullOrEmpty(x.Sku)).GroupBy(x => x.Sku, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First());

        foreach (var row in rows.Where(x => !x.IsRefused))
        {
            var parentSku = GetSection(row)?.ParentSku?.Trim();
            if (!string.IsNullOrEmpty(parentSku) && refused.TryGetValue(parentSku, out var parentRow))
            {
                row.Errors.Add($"Its parent, row {parentRow.Number} (SKU '{parentRow.Sku}'), was refused.");
            }
        }
    }

    // The same SKU in two rows: the later one is refused, as one call saves a product once.
    protected virtual void RefuseRepeatedSkus(IList<ProductSetupRow> rows)
    {
        var first = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows.Where(x => !string.IsNullOrEmpty(x.Sku)))
        {
            if (first.TryGetValue(row.Sku, out var number))
            {
                row.Errors.Add($"SKU '{row.Sku}' is in row {number} too: a call saves a product once.");
            }
            else
            {
                first[row.Sku] = row.Number;
            }
        }
    }

    // The products of the rows' SKUs and parent SKUs in the catalogs the user may read, by SKU; one search per 500 SKUs.
    protected virtual async Task<IDictionary<string, IList<CatalogProduct>>> FindProductsAsync(ClaimsPrincipal user, CatalogStoreView view, IList<ProductSetupRow> rows)
    {
        var skus = rows
            .Where(x => !x.IsRefused)
            .SelectMany(x => new[] { x.Sku, GetSection(x)?.ParentSku?.Trim() })
            .Where(x => !string.IsNullOrEmpty(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var result = new Dictionary<string, IList<CatalogProduct>>(StringComparer.OrdinalIgnoreCase);

        foreach (var batch in skus.Chunk(SkuBatchSize))
        {
            foreach (var product in await storeProducts.FindBySkusAsync(user, view, batch, ProductSetupService.ProductResponseGroup.ToString()))
            {
                if (!result.TryGetValue(product.Code, out var list))
                {
                    result[product.Code] = list = [];
                }

                list.Add(product);
            }
        }

        return result;
    }

    // A category of the store's tree, by its path or id, as customers browse it: in a virtual catalog, an own category takes
    // the one physical category linked directly into it, as products live in physical catalogs only. In an approved run,
    // read with the approver's access, a refusal counts the categories several share and names none.
    protected virtual async Task<ResolvedCategory> ResolveCategoryAsync(ClaimsPrincipal user, CatalogStoreView view, string value, IDictionary<string, ResolvedCategory> cache,
        bool isApprovedRun)
    {
        if (cache.TryGetValue(value, out var cached))
        {
            return cached;
        }

        var result = AbstractTypeFactory<ResolvedCategory>.TryCreateInstance();
        cache[value] = result;

        CatalogTreeNode node;
        try
        {
            node = await tree.FindAsync(user, view.StoreCatalog, value, CategoryResponseGroup, isApprovedRun);
        }
        catch (McpException ex)
        {
            result.Error = ex.Message;
            return result;
        }

        if (view.StoreCatalog.IsVirtual && node.Category.CatalogId.EqualsIgnoreCase(view.StoreCatalog.Id))
        {
            (node, result.Error) = await GetLinkedCategoryAsync(user, view, node, isApprovedRun);

            if (result.Error != null)
            {
                return result;
            }
        }

        // The category as a new product takes it: with its properties, inherited ones included.
        result.Category = (await categoryService.GetAsync([node.Category.Id], CategoryResponseGroup)).FirstOrDefault() ?? node.Category;
        result.Path = node.Path;

        if (!view.ReadableCatalogs.Any(x => x.Id.EqualsIgnoreCase(result.Category.CatalogId)))
        {
            result.Error = $"Category '{value}' was not found in the store's catalog. get_catalog_structure shows its categories.";
        }

        return result;
    }

    // The one category of a physical catalog linked directly into an own category of the store's virtual catalog, which a
    // product of that own category goes into; with the refusal when none or several are linked in. Every category linked
    // in counts, however many subcategories the own category has.
    protected virtual async Task<(CatalogTreeNode Node, string Error)> GetLinkedCategoryAsync(ClaimsPrincipal user, CatalogStoreView view, CatalogTreeNode node,
        bool isApprovedRun)
    {
        var linked = (await tree.GetLinkedChildrenAsync(user, view.StoreCatalog, node))
            .Where(x => !x.Category.CatalogId.EqualsIgnoreCase(view.StoreCatalog.Id))
            .ToList();

        if (linked.Count == 1)
        {
            return (linked[0], null);
        }

        var error = linked.Count switch
        {
            0 => $"No category of a physical catalog is linked into '{node.Path}'. Link one with apply_virtual_catalog_changes, or give the path of a linked category.",
            _ when isApprovedRun => $"{linked.Count} categories are linked into '{node.Path}'. Give the path of one of them.",
            _ => $"Several categories are linked into '{node.Path}': {string.Join(", ", linked.Select(x => $"'{x.Path}'"))}. Give the path of one of them.",
        };

        return (null, error);
    }

    protected virtual void ResolveExisting(ProductSetupRow row, CatalogProduct product, ResolvedCategory category)
    {
        row.Product = product;
        row.IsNewProduct = false;

        if (category == null || category.Category.Id.EqualsIgnoreCase(product.CategoryId))
        {
            return;
        }

        if (!category.Category.CatalogId.EqualsIgnoreCase(product.CatalogId))
        {
            row.Errors.Add($"Category '{category.Path}' is in another catalog than SKU '{row.Sku}': a product moves to another catalog in the back office.");
            return;
        }

        row.Category = category.Category;
        row.CategoryPath = category.Path;
    }

    // A new product, with its id known before the save, so a variation of the same call refers to it. A variation without
    // a category takes its parent's.
    protected virtual void ResolveNew(ProductSetupRow row, CatalogProductSection section, ResolvedCategory category)
    {
        var isVariation = !string.IsNullOrWhiteSpace(section.ParentSku);

        if (string.IsNullOrWhiteSpace(section.Name))
        {
            row.Errors.Add($"SKU '{row.Sku}' is new: a new product needs name.");
        }

        if (category == null && !isVariation)
        {
            row.Errors.Add($"SKU '{row.Sku}' is new: a new product needs category, its path as get_catalog_structure shows it, or its id.");
        }

        if (row.IsRefused)
        {
            return;
        }

        var product = AbstractTypeFactory<CatalogProduct>.TryCreateInstance();
        product.Id = Guid.NewGuid().ToString("N");
        product.Code = row.Sku;
        row.Product = product;
        row.IsNewProduct = true;

        if (category != null)
        {
            product.CatalogId = category.Category.CatalogId;
            product.CategoryId = category.Category.Id;
            product.Properties = CopyProperties(category.Category.Properties);
            row.Category = category.Category;
            row.CategoryPath = category.Path;
        }
    }

    // The parent of each variation row: a product of the store or a row of the call, in the same catalog, not a variation
    // itself. An existing product keeps its parent: it changes in the back office.
    protected virtual void ResolveParents(IList<ProductSetupRow> rows, IDictionary<string, IList<CatalogProduct>> products)
    {
        var bySku = rows.Where(x => !x.IsRefused && x.Product != null).GroupBy(x => x.Sku, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First());

        foreach (var row in rows.Where(x => !x.IsRefused && x.Product != null))
        {
            var parentSku = GetSection(row).ParentSku?.Trim();
            if (string.IsNullOrEmpty(parentSku))
            {
                CheckParentNotRemoved(row);
                continue;
            }

            var parent = FindParent(parentSku, bySku, products);

            if (parent == null)
            {
                row.Errors.Add(GetMissingParentError(rows, parentSku));
                continue;
            }

            if (row.IsNewProduct)
            {
                ResolveNewVariation(row, parent, parentSku);
            }
            else
            {
                CheckParentNotChanged(row, parent);
            }
        }
    }

    // A row of an existing variation that sends parent_sku empty is refused: a variation's parent changes in the back office.
    protected virtual void CheckParentNotRemoved(ProductSetupRow row)
    {
        if (!row.IsNewProduct && !string.IsNullOrEmpty(row.Product.MainProductId) && GetSection(row).ParentSku != null)
        {
            row.Errors.Add($"SKU '{row.Sku}' is a variation: its parent changes in the back office.");
        }
    }

    // A row of an existing product that names another parent than its own is refused: the parent changes in the back office.
    protected virtual void CheckParentNotChanged(ProductSetupRow row, CatalogProduct parent)
    {
        if (!parent.Id.EqualsIgnoreCase(row.Product.MainProductId))
        {
            var kind = string.IsNullOrEmpty(row.Product.MainProductId) ? "a product" : "a variation of another product";
            row.Errors.Add($"SKU '{row.Sku}' is {kind}: its parent changes in the back office.");
        }
    }

    // Why a parent SKU names no parent: its row was refused, or neither the store nor the call has it.
    protected virtual string GetMissingParentError(IList<ProductSetupRow> rows, string parentSku)
    {
        var refused = rows.FirstOrDefault(x => x.IsRefused && x.Sku.EqualsIgnoreCase(parentSku));

        return refused != null
            ? $"Its parent, row {refused.Number} (SKU '{parentSku}'), was refused."
            : $"Parent SKU '{parentSku}' was found neither in the store nor in this call.";
    }

    // The parent a parent SKU names: a row of the call, else the one product of the store with the SKU; null when neither
    // has it.
    protected virtual CatalogProduct FindParent(string parentSku, IDictionary<string, ProductSetupRow> rowsBySku, IDictionary<string, IList<CatalogProduct>> products)
    {
        if (rowsBySku.TryGetValue(parentSku, out var parentRow))
        {
            return parentRow.Product;
        }

        return products.TryGetValue(parentSku, out var found) && found.Count == 1 ? found[0] : null;
    }

    protected virtual void ResolveNewVariation(ProductSetupRow row, CatalogProduct parent, string parentSku)
    {
        if (!string.IsNullOrEmpty(parent.MainProductId))
        {
            row.Errors.Add($"Parent SKU '{parentSku}' is a variation itself: a variation's parent is a product.");
            return;
        }

        if (row.Category == null)
        {
            // A variation without a category of its own is filed with its parent.
            row.Product.CatalogId = parent.CatalogId;
            row.Product.CategoryId = parent.CategoryId;
            row.Product.Properties = CopyProperties(parent.Properties);
        }
        else if (!row.Product.CatalogId.EqualsIgnoreCase(parent.CatalogId))
        {
            row.Errors.Add($"Parent SKU '{parentSku}' is in another catalog: a variation is in its parent's catalog.");
            return;
        }

        row.Product.MainProductId = parent.Id;
    }

    // The product permission of each row, on the product's own catalog: catalog:products:create for a new product,
    // catalog:products:update for an existing one (each falls back to the catalog permission, as the API checks them).
    // Each is decided once per catalog.
    protected virtual async Task CheckPermissionsAsync(ClaimsPrincipal user, IList<ProductSetupRow> rows, bool isApprovedRun)
    {
        var decisions = new Dictionary<(string CatalogId, string Permission), bool>();

        foreach (var row in rows.Where(x => !x.IsRefused && x.Product != null))
        {
            var permission = row.IsNewProduct ? CatalogPermissions.ProductsCreate : CatalogPermissions.ProductsUpdate;
            if (!await access.IsAllowedAsync(user, row.Product, permission, decisions))
            {
                row.Errors.Add(isApprovedRun
                    ? $"The user who runs the change has no {permission} permission for the catalog of SKU '{row.Sku}'."
                    : $"Your {permission} permission does not cover the catalog of SKU '{row.Sku}'.");
            }
        }
    }

    // Properties a product takes from its category or parent, without their values.
    protected virtual List<Property> CopyProperties(IEnumerable<Property> properties)
    {
        return (properties ?? [])
            .Where(x => x.Type is PropertyType.Product or PropertyType.Variation)
            .Select(x =>
            {
                var copy = x.CloneTyped();
                copy.Values = [];
                return copy;
            })
            .ToList();
    }

    protected static CatalogProductSection GetSection(ProductSetupRow row)
    {
        return row.GetSection(CatalogProductSetupPart.PartName) as CatalogProductSection;
    }

    protected static string GetCatalogName(CatalogStoreView view, string catalogId)
    {
        return view.ReadableCatalogs.FirstOrDefault(x => x.Id.EqualsIgnoreCase(catalogId))?.Name ?? catalogId;
    }
}
