using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ModelContextProtocol;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The links of a virtual catalog as the virtual catalog tools name them: a category or a product of a physical catalog,
// found for the user of the call and refused, with the words of an unknown one, when the user may not read it. A link brings
// in objects of physical catalogs only: a physical category's parents are never virtual, so no link can close a loop, which
// would make outline building recurse without end.
public class CatalogLinkPlanner(
    CatalogAccess access,
    CatalogTree tree,
    ICatalogService catalogService,
    ICatalogSearchService catalogSearchService,
    ICategoryService categoryService,
    IProductSearchService productSearchService,
    ILinkSearchService linkSearchService)
{
    // The category or product a link request names, in a physical catalog the user may read. isApprovedRun: the answer is
    // kept for the requester, so a refusal names no id.
    public virtual async Task<CatalogLinkSource> ResolveAsync(ClaimsPrincipal user, CatalogLinkRequest request, bool isApprovedRun = false)
    {
        var category = request?.Category?.Trim();
        var sku = request?.Sku?.Trim();

        if (string.IsNullOrEmpty(category) == string.IsNullOrEmpty(sku))
        {
            throw new McpException("A link names a category or a product, one of them: { \"category\": \"Printers > Inkjet\", \"catalog\": \"MFD\" } or " +
                "{ \"sku\": \"HP-M404DN\", \"catalog\": \"MFD\" }.");
        }

        return string.IsNullOrEmpty(sku)
            ? await ResolveCategoryAsync(user, category, request.Catalog?.Trim(), isApprovedRun)
            : await ResolveProductAsync(user, sku, request.Catalog?.Trim(), isApprovedRun);
    }

    // Whether the object is linked into the target after the changes the call planned so far.
    public virtual async Task<bool> IsLinkedAsync(CatalogDraft draft, CatalogDraftCategory target, CatalogLinkSource source)
    {
        if (draft.PlannedLinks.TryGetValue(GetLinkKey(target, source), out var added))
        {
            return added;
        }

        if (draft.IsNewCatalog || target.IsNew)
        {
            return false;
        }

        var criteria = AbstractTypeFactory<LinkSearchCriteria>.TryCreateInstance();
        criteria.ObjectType = source.ObjectType;
        criteria.ObjectIds = [source.ObjectId];
        criteria.Take = 1;

        if (target.IsRoot)
        {
            criteria.CatalogIds = [draft.Catalog.Id];
        }
        else
        {
            criteria.CategoryIds = [target.Key];
        }

        return (await linkSearchService.SearchAsync(criteria)).TotalCount > 0;
    }

    // The products a linked category brings in: those of its own catalog in its subtree, in the database. The cost grows with
    // the subtree, not the catalog.
    public virtual async Task<int> CountProductsAsync(Category category)
    {
        var criteria = AbstractTypeFactory<ProductSearchCriteria>.TryCreateInstance();
        criteria.CatalogIds = [category.CatalogId];
        criteria.CategoryIds = [category.Id];
        criteria.SearchInChildren = true;
        criteria.Take = 0;

        return (await productSearchService.SearchNoCloneAsync(criteria)).TotalCount;
    }

    // A key of a link within one call: the target, and the object it brings in.
    public virtual string GetLinkKey(CatalogDraftCategory target, CatalogLinkSource source)
    {
        return $"{(target.IsRoot ? string.Empty : target.Key)}|{source.ObjectType}|{source.ObjectId}";
    }

    // A physical catalog by its id or its name, among the catalogs the user may read. A name that several catalogs share is
    // refused with their ids; in an approved run, read with the approver's access, with their count.
    public virtual async Task<Catalog> FindCatalogAsync(ClaimsPrincipal user, string idOrName, bool isApprovedRun = false)
    {
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            throw new McpException("A link needs the catalog of the category or product it brings in: its id or name.");
        }

        var value = idOrName.Trim();
        var catalog = await catalogService.GetNoCloneAsync(value);

        if (catalog == null || !await access.IsAllowedAsync(user, catalog, CatalogPermissions.Read))
        {
            var named = new List<Catalog>();

            foreach (var candidate in (await catalogSearchService.SearchAllNoCloneAsync(AbstractTypeFactory<CatalogSearchCriteria>.TryCreateInstance()))
                .Where(x => x.Name.EqualsIgnoreCase(value)))
            {
                if (await access.IsAllowedAsync(user, candidate, CatalogPermissions.Read))
                {
                    named.Add(candidate);
                }
            }

            if (named.Count > 1)
            {
                throw new McpException($"{named.Count} catalogs are named '{value}': give the id of one of " +
                    (isApprovedRun ? "them." : $"{string.Join(", ", named.Select(x => x.Id))}."));
            }

            catalog = named.FirstOrDefault()
                ?? throw new McpException($"Catalog '{value}' is not among the catalogs you may read. get_catalog_overview names the catalogs of the " +
                    "stores you manage.");
        }

        if (catalog.IsVirtual)
        {
            throw new McpException($"Catalog '{catalog.Name}' is a virtual catalog: a link brings in categories and products of physical catalogs " +
                "only, so no link can close a loop.");
        }

        return catalog;
    }

    // A category by its id, by its path in the catalog, or by a path that starts with its catalog: "MFD > Inkjet Printers".
    protected virtual async Task<CatalogLinkSource> ResolveCategoryAsync(ClaimsPrincipal user, string category, string catalogIdOrName, bool isApprovedRun)
    {
        Category found = null;

        if (string.IsNullOrEmpty(catalogIdOrName) && !category.Contains('>'))
        {
            found = (await categoryService.GetAsync([category], $"{CategoryResponseGroup.Info},{CategoryResponseGroup.WithOutlines}")).FirstOrDefault();

            if (found == null || !await access.IsAllowedAsync(user, found, CatalogPermissions.CategoriesRead))
            {
                throw new McpException($"Category '{category}' was not found among the categories you may read. Give its id, or its path with " +
                    "catalog, as get_catalog_structure shows them.");
            }
        }
        else
        {
            var path = category;

            if (string.IsNullOrEmpty(catalogIdOrName))
            {
                var names = category.Split('>', 2, StringSplitOptions.TrimEntries);
                catalogIdOrName = names[0];
                path = names[1];
            }

            if (string.IsNullOrEmpty(path))
            {
                throw new McpException($"'{category}' names no category: give its path after its catalog, such as 'MFD > Inkjet Printers'.");
            }

            // The catalog is one the user may read: its categories too, as catalog:categories:read falls back to catalog:read. A
            // path that names none is refused with the words of an unknown category.
            var catalog = await FindCatalogAsync(user, catalogIdOrName, isApprovedRun);
            found = (await tree.FindAsync(user, catalog, path, $"{CategoryResponseGroup.Info},{CategoryResponseGroup.WithOutlines}", isApprovedRun)).Category;
        }

        var own = await catalogService.GetNoCloneAsync(found.CatalogId);

        if (own == null || own.IsVirtual)
        {
            throw new McpException($"Category '{found.Name}' belongs to a virtual catalog: a link brings in categories and products of physical " +
                "catalogs only, so no link can close a loop.");
        }

        var source = AbstractTypeFactory<CatalogLinkSource>.TryCreateInstance();
        source.Catalog = own;
        source.Category = found;
        source.Label = $"category '{GetOwnPath(found)}' of catalog '{own.Name}'";

        return source;
    }

    // A product by its SKU in a physical catalog: a SKU is unique there only.
    protected virtual async Task<CatalogLinkSource> ResolveProductAsync(ClaimsPrincipal user, string sku, string catalogIdOrName, bool isApprovedRun)
    {
        if (string.IsNullOrEmpty(catalogIdOrName))
        {
            throw new McpException($"The link of SKU '{sku}' needs catalog: the id or name of the product's catalog, as a SKU is unique in its catalog only.");
        }

        var catalog = await FindCatalogAsync(user, catalogIdOrName, isApprovedRun);
        var criteria = AbstractTypeFactory<ProductSearchCriteria>.TryCreateInstance();
        criteria.CatalogIds = [catalog.Id];
        criteria.Skus = [sku];
        criteria.SearchInVariations = true;
        criteria.ResponseGroup = ItemResponseGroup.ItemInfo.ToString();
        criteria.Take = 1;

        // The catalog is one the user may read: its products too, as catalog:products:read falls back to catalog:read.
        var product = (await productSearchService.SearchAsync(criteria)).Results.FirstOrDefault();

        if (product == null)
        {
            throw new McpException($"SKU '{sku}' is not among the products you may read in catalog '{catalog.Name}'.");
        }

        if (!string.IsNullOrEmpty(product.MainProductId))
        {
            throw new McpException($"SKU '{sku}' is a variation: link its product, which brings its variations with it.");
        }

        var source = AbstractTypeFactory<CatalogLinkSource>.TryCreateInstance();
        source.Catalog = catalog;
        source.Product = product;
        source.Label = $"product '{product.Code}' of catalog '{catalog.Name}'";

        return source;
    }

    // The category's path in its own catalog: "Printers > Inkjet Printers".
    public virtual string GetOwnPath(Category category)
    {
        var outline = category.Outlines?.FirstOrDefault(x => x.Items?.FirstOrDefault()?.Id.EqualsIgnoreCase(category.CatalogId) == true);

        return outline == null ? category.Name : string.Join(CatalogTree.PathSeparator, outline.Items.Skip(1).Select(x => x.Name));
    }
}
