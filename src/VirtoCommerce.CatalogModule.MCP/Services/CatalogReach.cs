using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Model.Search;
using VirtoCommerce.StoreModule.Core.Services;
using StorePermissions = VirtoCommerce.StoreModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The stores a catalog reaches: those that sell from it directly, and those whose catalog links its categories or
// products. A change of the catalog reaches every one of them, whether the user may read them or not, so an answer counts
// them all and names only the ones the user may read: the only figure about objects the user may not read.
public class CatalogReach(IStoreSearchService storeSearchService, IProductSetupService productSetupService, CatalogAccess access)
{
    // Every store under each catalog it sells from, its own catalog included, read once per call: an installation has
    // few stores. storeCatalogs: the stores' catalogs the call worked out already, by store id, which are taken as they are;
    // the ones worked out here are added, so the call works out each store's catalogs once.
    public virtual async Task<IDictionary<string, IList<Store>>> GetStoresByCatalogAsync(IDictionary<string, StoreCatalogs> storeCatalogs = null)
    {
        var result = new Dictionary<string, IList<Store>>(StringComparer.OrdinalIgnoreCase);
        var criteria = AbstractTypeFactory<StoreSearchCriteria>.TryCreateInstance();
        var stores = await storeSearchService.SearchAllNoCloneAsync(criteria);
        storeCatalogs ??= new Dictionary<string, StoreCatalogs>(StringComparer.OrdinalIgnoreCase);

        foreach (var store in stores.Where(x => !string.IsNullOrEmpty(x.Catalog)))
        {
            if (!storeCatalogs.TryGetValue(store.Id, out var catalogs))
            {
                catalogs = await productSetupService.GetStoreCatalogsAsync(store);
                storeCatalogs[store.Id] = catalogs;
            }

            var catalogIds = catalogs.Catalogs.Select(x => x.Id).Append(store.Catalog).Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var catalogId in catalogIds)
            {
                if (!result.TryGetValue(catalogId, out var list))
                {
                    list = [];
                    result[catalogId] = list;
                }

                list.Add(store);
            }
        }

        return result;
    }

    // "B2B-store, Foo and 2 other stores", "2 stores you may not read", or "no store".
    public virtual string Describe(ClaimsPrincipal user, IDictionary<string, IList<Store>> storesByCatalog, string catalogId)
    {
        return DescribeStores(user, storesByCatalog.TryGetValue(catalogId, out var list) ? list : []);
    }

    // The stores a change of products of the catalogs reaches, as a sentence: the stores the user may read are named and the
    // others counted. view: the store of the call, whose catalogs the call worked out already.
    public virtual async Task<string> DescribeProductStoresAsync(ClaimsPrincipal user, IList<string> catalogIds, CatalogStoreView view = null)
    {
        var known = new Dictionary<string, StoreCatalogs>(StringComparer.OrdinalIgnoreCase);

        if (view?.StoreCatalogs != null)
        {
            known[view.Store.Id] = view.StoreCatalogs;
        }

        var storesByCatalog = await GetStoresByCatalogAsync(known);
        var stores = catalogIds
            .SelectMany(x => storesByCatalog.TryGetValue(x, out var list) ? list : [])
            .DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return $"The products are sold by {DescribeStores(user, stores)}.";
    }

    protected virtual string DescribeStores(ClaimsPrincipal user, IList<Store> stores)
    {
        var names = stores
            .Where(x => access.IsGranted(user, StorePermissions.Read, CatalogAccess.StoreScopeType, x.Id))
            .Select(x => x.Name ?? x.Id)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var others = stores.Count - names.Count;

        if (names.Count == 0)
        {
            return others switch
            {
                0 => "no store",
                1 => "1 store you may not read",
                _ => $"{others} stores you may not read",
            };
        }

        var named = string.Join(", ", names);

        return others switch
        {
            0 => named,
            1 => $"{named} and 1 other store",
            _ => $"{named} and {others} other stores",
        };
    }
}
