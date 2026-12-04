using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.Search.Indexing;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.SearchModule.Core.Extensions;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// Of the catalogs the user may read and of none they may not: the index lists a product under every catalog that links
// it, so an unreadable catalog's product linked into a readable one is left out.
public class StoreProductIndex(ISearchProvider searchProvider, StorefrontProductIndex storefront)
{
    public const string CatalogField = StorefrontProductIndex.CatalogField;
    public const string ModifiedDateField = ProductSetupService.IndexFields.ModifiedDate;
    public const string NameSortField = "__sort";

    public virtual async Task<long> CountAsync(CatalogStoreView view, IFilter filter = null, string outline = null)
    {
        if (view.ReadableCatalogs.Count == 0)
        {
            return 0;
        }

        return await storefront.CountAsync(GetFilters(view, outline).Append(filter).Where(x => x != null).And());
    }

    public virtual async Task<(IList<string> Ids, long TotalCount)> SearchAsync(CatalogStoreView view, string keyword, string outline,
        IList<SortingField> sorting, int skip, int take)
    {
        if (view.ReadableCatalogs.Count == 0)
        {
            return ([], 0);
        }

        var request = AbstractTypeFactory<SearchRequest>.TryCreateInstance();
        request.SearchKeywords = string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim();
        request.SearchFields = [IndexDocumentExtensions.ContentFieldName];
        request.Filter = GetFilters(view, outline).And();
        request.Sorting = sorting;
        request.Skip = skip;
        request.Take = take;
        // Only the ids: the documents may hold the whole product.
        request.IncludeFields = [ModifiedDateField];

        var response = await searchProvider.SearchAsync(KnownDocumentTypes.Product, request);

        return ((response?.Documents ?? []).Select(x => x.Id).ToList(), response?.TotalCount ?? 0);
    }

    public virtual IFilter GetListedFilter(DateTime now)
    {
        return storefront.GetListedFilter(now);
    }

    public virtual IFilter GetHiddenFilter()
    {
        return storefront.GetHiddenFilter();
    }

    public virtual IFilter GetOutsideDatesFilter(DateTime now)
    {
        return storefront.GetOutsideDatesFilter(now);
    }

    public virtual IFilter GetWithinDatesFilter(DateTime now)
    {
        return storefront.GetWithinDatesFilter(now);
    }

    // outline: "catalog/category/..." in the store's catalog, or null for the whole catalog.
    protected virtual IList<IFilter> GetFilters(CatalogStoreView view, string outline)
    {
        var filters = new List<IFilter>
        {
            storefront.GetOutlineFilter(outline ?? view.StoreCatalog.Id),
            storefront.GetProductFilter(),
            FiltersHelper.CreateTermFilter(CatalogField, view.ReadableCatalogs.Select(x => x.Id)),
        };

        if (view.HasOtherCatalogs)
        {
            filters.Add(FiltersHelper.CreateTermFilter(CatalogField, view.OtherCatalogIds).Not());
        }

        return filters;
    }
}
