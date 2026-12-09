using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Authorization;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Security;
using VirtoCommerce.StoreModule.Core.Services;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;
using StorePermissions = VirtoCommerce.StoreModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The platform's own rules: a store by Store's rule (store:read, StoreSelectedScope), catalog objects through the
// catalog handler as the catalog API checks them, prices, stock and centers by global grants only.
public class CatalogAccess(
    IAuthorizationService authorizationService,
    IStoreService storeService,
    ICatalogService catalogService,
    IProductSetupService productSetupService)
{
    public const string StoreScopeType = nameof(StoreSelectedScope);

    public virtual async Task<Store> GetReadableStoreAsync(ClaimsPrincipal user, string storeId)
    {
        if (string.IsNullOrWhiteSpace(storeId))
        {
            throw new McpException("store_id is required. get_catalog_overview lists the stores you manage.");
        }

        if (!IsGranted(user, StorePermissions.Read, StoreScopeType, storeId))
        {
            throw new McpForbiddenException($"Your {StorePermissions.Read} permission does not cover store '{storeId}'.");
        }

        return await storeService.GetByIdAsync(storeId)
            ?? throw new McpException($"Store '{storeId}' was not found. get_catalog_overview lists the stores you manage.");
    }

    // storeCatalogs: worked out already in the call, such as for another user's view of the store.
    public virtual async Task<CatalogStoreView> GetStoreViewAsync(ClaimsPrincipal user, string storeId, StoreCatalogs storeCatalogs = null)
    {
        var store = await GetReadableStoreAsync(user, storeId);

        return await GetStoreViewAsync(user, store, storeCatalogs);
    }

    public virtual async Task<CatalogStoreView> GetStoreViewAsync(ClaimsPrincipal user, Store store, StoreCatalogs storeCatalogs = null)
    {
        storeCatalogs ??= await productSetupService.GetStoreCatalogsAsync(store);

        if (storeCatalogs.StoreCatalog == null)
        {
            throw new McpException($"Store '{store.Id}' has no catalog, or its catalog was not found: give it one with apply_store_setup " +
                "and the 'catalog' section.");
        }

        var readableIds = await GetReadableCatalogIdsAsync(user, storeCatalogs.Catalogs);
        var view = AbstractTypeFactory<CatalogStoreView>.TryCreateInstance();
        view.Store = store;
        view.StoreCatalog = storeCatalogs.StoreCatalog;
        view.StoreCatalogs = storeCatalogs;
        view.ReadableCatalogs = storeCatalogs.Catalogs.Where(x => readableIds.ContainsIgnoreCase(x.Id)).ToList();
        view.OtherCatalogIds = storeCatalogs.Catalogs.Select(x => x.Id).Where(x => !readableIds.ContainsIgnoreCase(x)).ToList();
        view.IndexFiguresExact = !view.OtherCatalogIds.Any(other =>
            storeCatalogs.LinkedFrom.TryGetValue(other, out var linking) && linking.Any(readableIds.ContainsIgnoreCase));
        view.CategoryReadableCatalogIds = await GetCategoryReadableCatalogIdsAsync(user, view.ReadableCatalogs.Prepend(view.StoreCatalog).Select(x => x.Id).ToList());

        return view;
    }

    // Checked as the catalog tree checks a category: catalog:categories:read on its catalog.
    public virtual async Task<IList<string>> GetCategoryReadableCatalogIdsAsync(ClaimsPrincipal user, IList<string> catalogIds)
    {
        var result = new List<string>();

        foreach (var catalogId in catalogIds.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var category = AbstractTypeFactory<Category>.TryCreateInstance();
            category.CatalogId = catalogId;

            if (await IsAllowedAsync(user, category, CatalogPermissions.CategoriesRead))
            {
                result.Add(catalogId);
            }
        }

        return result;
    }

    // Each catalog checked on its own, so catalog:products:read falls back to catalog:read per catalog: one check of
    // all would keep the first permission that leaves any of them and never fall back for the others.
    public virtual async Task<IList<string>> GetReadableCatalogIdsAsync(ClaimsPrincipal user, IList<Catalog> catalogs, string permission = CatalogPermissions.ProductsRead)
    {
        var result = new List<string>();

        foreach (var catalog in catalogs ?? [])
        {
            if (await IsAllowedAsync(user, catalog, permission))
            {
                result.Add(catalog.Id);
            }
        }

        return result;
    }

    public virtual async Task<bool> IsAllowedAsync(ClaimsPrincipal user, object resource, string permission)
    {
        var result = await authorizationService.AuthorizeAsync(user, resource, new CatalogAuthorizationRequirement(permission));

        return result.Succeeded;
    }

    // Decided once per catalog and permission: the catalog handler decides such an object by its catalog id alone and
    // the base handler by the user's grants alone, so one call's decisions serve every object of a catalog.
    public virtual async Task<bool> IsAllowedAsync(ClaimsPrincipal user, IHasCatalogId resource, string permission,
        IDictionary<(string CatalogId, string Permission), bool> decisions)
    {
        var key = (resource.CatalogId, permission);

        if (!decisions.TryGetValue(key, out var allowed))
        {
            allowed = await IsAllowedAsync(user, resource, permission);
            decisions[key] = allowed;
        }

        return allowed;
    }

    // refusal: a text that names only what the user sent.
    public virtual async Task EnsureAllowedAsync(ClaimsPrincipal user, object resource, string permission, string refusal)
    {
        if (!await IsAllowedAsync(user, resource, permission))
        {
            throw new McpForbiddenException(refusal);
        }
    }

    public virtual async Task<IList<T>> FilterAllowedAsync<T>(ClaimsPrincipal user, IEnumerable<T> items, string permission)
        where T : IHasCatalogId
    {
        var result = new List<T>();
        var decisions = new Dictionary<(string CatalogId, string Permission), bool>();

        foreach (var item in items ?? [])
        {
            if (await IsAllowedAsync(user, item, permission, decisions))
            {
                result.Add(item);
            }
        }

        return result;
    }

    // An unknown id and one the user may not read get the same answer, which tells nothing about unreadable catalogs.
    public virtual async Task<Catalog> GetReadableCatalogAsync(ClaimsPrincipal user, string catalogId)
    {
        if (string.IsNullOrWhiteSpace(catalogId))
        {
            throw new McpException("catalog_id is required. get_catalog_overview names the catalogs of the stores you manage.");
        }

        var catalog = await catalogService.GetByIdAsync(catalogId.Trim());

        if (catalog == null || !await IsAllowedAsync(user, catalog, CatalogPermissions.Read))
        {
            throw new McpException($"Catalog '{catalogId}' is not among the catalogs you may read. get_catalog_overview names the catalogs of the " +
                "stores you manage.");
        }

        return catalog;
    }

    // Catalog's part on the product's own catalog, any other part by a global grant: its module cannot limit it.
    public virtual async Task<bool> CanReadPartAsync(ClaimsPrincipal user, IProductSetupPart part, CatalogProduct product)
    {
        var permission = part.Permissions?.Read;

        if (string.IsNullOrEmpty(permission))
        {
            return false;
        }

        return part.Permissions.ScopeType.EqualsIgnoreCase(ProductSetupPermissions.CatalogScopeType)
            ? await IsAllowedAsync(user, product, permission)
            : IsGranted(user, permission, scopeType: null, value: null);
    }

    // A part whose module names no read permission shows to no one.
    public virtual string GetReadRequirement(IProductSetupPart part)
    {
        var permission = part.Permissions?.Read;

        return string.IsNullOrEmpty(permission) ? "its module names no permission to read it" : $"needs {permission}";
    }

    // A permission whose module cannot limit it (no scope type) counts only when it is granted globally.
    public virtual bool IsGranted(ClaimsPrincipal user, string permission, string scopeType, string value)
    {
        return user.IsGranted(permission, scopeType, value);
    }
}
