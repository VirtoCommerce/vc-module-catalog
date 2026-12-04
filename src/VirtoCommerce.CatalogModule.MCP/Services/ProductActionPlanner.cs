using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Jobs;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The products that delete_products, take_products_off_sale and put_products_on_sale name, resolved and planned for a
// user in a store. Each name is a SKU of the catalogs the user may read, or a product id when two catalogs hold the SKU,
// and the action's permission is checked on the product's own catalog. The plan is the flags the action sets, with the
// check of the product as it would be on sale, or the variations a deletion takes. A product that cannot be resolved or
// planned is refused with the reason; the others go on.
public class ProductActionPlanner(
    CatalogAccess access,
    StoreProducts storeProducts,
    IItemService itemService,
    IProductSetupService setupService,
    ProductVariations variations)
{
    // The SKUs one product search looks up.
    public const int SkuBatchSize = 500;

    // What a deletion's dry run reads of a product: its catalog, and its outlines, by which the preview counts the products
    // by category. The approved run and the job read the catalog only.
    public const string DeleteResponseGroup = $"{nameof(ItemResponseGroup.ItemInfo)},{nameof(ItemResponseGroup.Outlines)}";

    // The products of the names, each row at its place in the call (from 1): the product as found, with its catalog, or the
    // reason it is refused; the plan reads each product again. isApprovedRun: the answer is kept for the requester, so a
    // refusal names no catalog the call does not name.
    public virtual async Task<IList<ProductSetupRow>> ResolveAsync(ClaimsPrincipal user, CatalogStoreView view, string action, IList<string> names,
        bool isApprovedRun)
    {
        var rows = names.Select((name, i) => CreateRow(i + 1, name)).ToList();
        var (bySku, byId) = await FindAsync(user, view, rows, nameof(ItemResponseGroup.ItemInfo));
        var first = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows.Where(x => !x.IsRefused))
        {
            var product = ResolveProduct(view, action, row, bySku, byId, isApprovedRun);
            if (product == null)
            {
                continue;
            }

            if (first.TryGetValue(product.Id, out var number))
            {
                row.Errors.Add($"It names the same product as row {number}: a call changes a product once.");
                continue;
            }

            first[product.Id] = row.Number;
            row.Sku = product.Code;
            row.Product = product;
        }

        await CheckPermissionsAsync(user, rows, GetPermission(action), isApprovedRun);

        return rows;
    }

    // The rows of an approved change that another user requested, as ResolveAsync resolved them for the user who runs it,
    // the approver: the names are resolved for the requester too, in the requester's view of the store, so a product is
    // changed only when both may work on it. A row refused for the requester, or whose name the requester resolves to
    // another product, is the requester's row, refused with the requester's reasons as the requester's dry run gives them:
    // they name nothing the requester may not see.
    public virtual async Task<IList<ProductSetupRow>> RefuseForRequesterAsync(ClaimsPrincipal requester, CatalogStoreView requesterView, string action,
        IList<string> names, IList<ProductSetupRow> rows)
    {
        var requesterRows = await ResolveAsync(requester, requesterView, action, names, isApprovedRun: false);

        return rows.Select((row, i) => MergeRequesterRow(row, requesterRows[i])).ToList();
    }

    // The row both may work on: the user's, or the requester's when the requester's is refused or names another product.
    protected virtual ProductSetupRow MergeRequesterRow(ProductSetupRow row, ProductSetupRow requesterRow)
    {
        if (!row.IsRefused && !requesterRow.IsRefused && !IsSameProduct(row, requesterRow))
        {
            requesterRow.Errors.Add($"SKU '{requesterRow.Sku}' names another product for the user who runs the change: name the product by its id.");
        }

        return requesterRow.IsRefused ? requesterRow : row;
    }

    // The same product, by its id.
    protected virtual bool IsSameProduct(ProductSetupRow row, ProductSetupRow requesterRow)
    {
        return row.Product.Id.EqualsIgnoreCase(requesterRow.Product.Id);
    }

    // The action's plan of the rows that are not refused, on their products as they are now: the flags it sets on them
    // (copies), the check of a product as it would be on sale, and the variations of the products that the call does not
    // name.
    public virtual async Task<ProductActionPlan> PlanAsync(ClaimsPrincipal user, CatalogStoreView view, string action, string mode,
        IList<ProductSetupRow> rows, bool isApprovedRun)
    {
        var plan = AbstractTypeFactory<ProductActionPlan>.TryCreateInstance();
        plan.Rows = rows;
        await LoadAsync(action, rows, isApprovedRun);

        var planned = rows.Where(x => !x.IsRefused).ToList();
        var named = planned.Select(x => x.Product.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (productId, ids) in await variations.GetIdsByProductAsync(named.ToList()))
        {
            var others = ids.Where(x => !named.Contains(x)).ToList();
            if (others.Count > 0)
            {
                plan.Variations[productId] = others;
            }
        }

        foreach (var row in planned)
        {
            var partPlan = AbstractTypeFactory<McpSetupPartPlan>.TryCreateInstance();
            row.Plans[CatalogProductSetupPart.PartName] = partPlan;
            PlanRow(action, mode, row.Product, partPlan);
        }

        if (action == ProductActions.PutOnSale)
        {
            await CheckSaleAsync(user, view, planned, isApprovedRun);
        }

        return plan;
    }

    // The products of the rows as they are now, read with what the action needs; one deleted since it was found is refused.
    protected virtual async Task LoadAsync(string action, IList<ProductSetupRow> rows, bool isApprovedRun)
    {
        var resolved = rows.Where(x => !x.IsRefused).ToList();
        if (resolved.Count == 0)
        {
            return;
        }

        var products = (await itemService.GetAsync(resolved.Select(x => x.Product.Id).ToList(), GetResponseGroup(action, isApprovedRun)))
            .ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var row in resolved)
        {
            if (products.TryGetValue(row.Product.Id, out var product))
            {
                row.Product = product;
            }
            else
            {
                row.Errors.Add("It no longer exists: it was deleted since it was found.");
            }
        }
    }

    // What the action reads of a product: a deletion its catalog, and in the dry run its outlines (DeleteResponseGroup); a
    // change of state saves the product, and the check reads what the storefront shows.
    protected virtual string GetResponseGroup(string action, bool isApprovedRun)
    {
        if (action == ProductActions.Delete)
        {
            return isApprovedRun ? nameof(ItemResponseGroup.ItemInfo) : DeleteResponseGroup;
        }

        return ProductSetupService.ProductResponseGroup.ToString();
    }

    // The products API's permission for the action.
    public virtual string GetPermission(string action)
    {
        return action == ProductActions.Delete ? CatalogPermissions.ProductsDelete : CatalogPermissions.ProductsUpdate;
    }

    protected virtual ProductSetupRow CreateRow(int number, string name)
    {
        var row = AbstractTypeFactory<ProductSetupRow>.TryCreateInstance();
        row.Number = number;
        row.Sku = name?.Trim();

        if (string.IsNullOrEmpty(row.Sku))
        {
            row.Errors.Add("An empty name: name each product by its SKU, or by its id.");
        }

        return row;
    }

    // The products of the names by SKU in the catalogs the user may read, one search per 500 SKUs; then the names no SKU
    // matched, as product ids, kept when the product's catalog is one of those.
    protected virtual async Task<(IDictionary<string, IList<CatalogProduct>> BySku, IDictionary<string, CatalogProduct> ById)> FindAsync(
        ClaimsPrincipal user, CatalogStoreView view, IList<ProductSetupRow> rows, string responseGroup)
    {
        var names = rows.Where(x => !x.IsRefused).Select(x => x.Sku).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var bySku = new Dictionary<string, IList<CatalogProduct>>(StringComparer.OrdinalIgnoreCase);

        foreach (var batch in names.Chunk(SkuBatchSize))
        {
            foreach (var product in await storeProducts.FindBySkusAsync(user, view, batch, responseGroup))
            {
                if (!bySku.TryGetValue(product.Code, out var list))
                {
                    bySku[product.Code] = list = [];
                }

                list.Add(product);
            }
        }

        var byId = new Dictionary<string, CatalogProduct>(StringComparer.OrdinalIgnoreCase);
        var ids = names.Where(x => !bySku.ContainsKey(x)).ToList();

        if (ids.Count > 0)
        {
            foreach (var product in (await itemService.GetAsync(ids, responseGroup)).Where(x => view.ReadableCatalogs.Any(c => c.Id.EqualsIgnoreCase(x.CatalogId))))
            {
                byId[product.Id] = product;
            }
        }

        return (bySku, byId);
    }

    protected virtual CatalogProduct ResolveProduct(CatalogStoreView view, string action, ProductSetupRow row,
        IDictionary<string, IList<CatalogProduct>> bySku, IDictionary<string, CatalogProduct> byId, bool isApprovedRun)
    {
        if (bySku.TryGetValue(row.Sku, out var found))
        {
            if (found.Count == 1)
            {
                return found[0];
            }

            row.Errors.Add(isApprovedRun
                ? $"SKU '{row.Sku}' is in two catalogs of the store: name the product by its id."
                : $"SKU '{row.Sku}' is in {found.Count} catalogs of the store: " +
                  $"{string.Join(", ", found.Select(x => $"'{GetCatalogName(view, x.CatalogId)}' (product id {x.Id})"))}. Name the product by its id.");

            return null;
        }

        if (byId.TryGetValue(row.Sku, out var product))
        {
            return product;
        }

        var unknown = storeProducts.GetUnknownSkuText(view, row.Sku);
        row.Errors.Add(action == ProductActions.Delete ? $"{unknown} A product that is deleted already is not found either." : unknown);

        return null;
    }

    // The action's permission on each product's own catalog, as the products API checks it, decided once per catalog.
    protected virtual async Task CheckPermissionsAsync(ClaimsPrincipal user, IList<ProductSetupRow> rows, string permission, bool isApprovedRun)
    {
        var decisions = new Dictionary<(string CatalogId, string Permission), bool>();

        foreach (var row in rows.Where(x => !x.IsRefused))
        {
            if (!await access.IsAllowedAsync(user, row.Product, permission, decisions))
            {
                row.Errors.Add(isApprovedRun
                    ? $"The user who runs the change has no {permission} permission for the catalog of SKU '{row.Sku}'."
                    : $"Your {permission} permission does not cover the catalog of SKU '{row.Sku}'.");
            }
        }
    }

    // The flags the action sets on the product, a copy; a deletion only says so.
    protected virtual void PlanRow(string action, string mode, CatalogProduct product, McpSetupPartPlan plan)
    {
        switch (action)
        {
            case ProductActions.Delete:
                plan.AddChange("product", product.Name, "deleted");
                break;
            case ProductActions.TakeOffSale when mode == ProductActions.Hidden:
                plan.AddChange("active", product.IsActive, false);
                product.IsActive = false;
                break;
            case ProductActions.TakeOffSale:
                plan.AddChange("buyable", product.IsBuyable, false);
                product.IsBuyable = false;
                break;
            case ProductActions.PutOnSale:
                plan.AddChange("active", product.IsActive, true);
                plan.AddChange("buyable", product.IsBuyable, true);
                product.IsActive = true;
                product.IsBuyable = true;
                break;
        }
    }

    // A product goes on sale only when nothing else keeps it from being bought: the check runs on the product as the plan
    // leaves it, active and buyable. It checks the products a batch at a time, as the job does: the check reads them in the
    // search index in one request, and a search provider returns at most so many documents a request (Azure AI Search and
    // Algolia 1,000).
    protected virtual async Task CheckSaleAsync(ClaimsPrincipal user, CatalogStoreView view, IList<ProductSetupRow> rows, bool isApprovedRun)
    {
        if (rows.Count == 0)
        {
            return;
        }

        var findings = new List<McpFinding>();

        foreach (var batch in rows.Chunk(ProductActionJob.BatchSize))
        {
            findings.AddRange(await setupService.CheckAsync(view.Store, batch.Select(x => x.Product).ToList(), view.StoreCatalogs));
        }

        var findingsByProduct = findings.ToLookup(x => x.ObjectId, StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var blocking = findingsByProduct[row.Product.Id].Where(setupService.BlocksSale).ToList();

            if (blocking.Count > 0)
            {
                var reasons = await GetReasonsAsync(user, row.Product, blocking, isApprovedRun);
                row.Plans[CatalogProductSetupPart.PartName].Errors.Add($"Something else keeps it from being bought: {string.Join("; ", reasons)}. " +
                    "get_product shows how to fix it.");
            }
        }
    }

    // Catalog's findings by title, as the user found the product; another part's by title only in a dry run and when the
    // user may read the part, else counted: an approved run's answer is kept for the requester.
    protected virtual async Task<IList<string>> GetReasonsAsync(ClaimsPrincipal user, CatalogProduct product, IList<McpFinding> blocking, bool isApprovedRun)
    {
        var parts = setupService.GetParts();
        var reasons = new List<string>();

        foreach (var group in blocking.GroupBy(x => x.Category, StringComparer.OrdinalIgnoreCase))
        {
            var part = parts.FirstOrDefault(x => x.Name.EqualsIgnoreCase(group.Key));
            var isCatalogPart = group.Key.EqualsIgnoreCase(CatalogProductSetupPart.PartName);

            if (isCatalogPart || (!isApprovedRun && part != null && await access.CanReadPartAsync(user, part, product)))
            {
                reasons.AddRange(group.Select(x => x.Title));
                continue;
            }

            reasons.Add(CountReasons(part, group.Key, group.Count(), isApprovedRun));
        }

        return reasons;
    }

    // A part's findings counted, not named: "Prices: 2 findings keep it from being bought", with the permission that reads
    // them, except in an approved run. part: null when no installed part has the findings' name.
    protected virtual string CountReasons(IProductSetupPart part, string partName, int count, bool isApprovedRun)
    {
        var keep = count == 1 ? "1 finding keeps" : $"{count} findings keep";
        var requirement = isApprovedRun || part == null ? string.Empty : $" ({access.GetReadRequirement(part)})";

        return $"{part?.Title ?? partName}: {keep} it from being bought{requirement}";
    }

    protected static string GetCatalogName(CatalogStoreView view, string catalogId)
    {
        return view.ReadableCatalogs.FirstOrDefault(x => x.Id.EqualsIgnoreCase(catalogId))?.Name ?? catalogId;
    }
}
