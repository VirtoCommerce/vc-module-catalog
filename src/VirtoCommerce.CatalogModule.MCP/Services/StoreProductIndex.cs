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

// A store's products in the search index, as one user may see them, in the index's own terms, so that every figure is
// one query whose cost does not grow with the catalog: a count asks for one document (Take = 1), and a list for one page.
// The products are those the storefront can reach from the store's catalog (__outline), products and not variations, of
// a catalog the user may read and of none the user may not read: the index lists a product under every catalog that
// links it, so a product of a catalog the user may not read, linked into a readable one, is left out. The storefront's
// own terms come from StorefrontProductIndex, which the store's readiness rule uses too.
public class StoreProductIndex(ISearchProvider searchProvider, StorefrontProductIndex storefront)
{
    public const string OutlineField = StorefrontProductIndex.OutlineField;
    public const string CatalogField = StorefrontProductIndex.CatalogField;
    public const string IsField = StorefrontProductIndex.IsField;
    public const string StatusField = StorefrontProductIndex.StatusField;
    public const string StartDateField = StorefrontProductIndex.StartDateField;
    public const string EndDateField = StorefrontProductIndex.EndDateField;
    public const string ModifiedDateField = "modifieddate";
    public const string NameSortField = "__sort";

    // How many of the user's products of the store the filter matches; 0 without a catalog the user may read.
    public virtual async Task<long> CountAsync(CatalogStoreView view, IFilter filter = null, string outline = null)
    {
        if (view.ReadableCatalogs.Count == 0)
        {
            return 0;
        }

        var request = AbstractTypeFactory<SearchRequest>.TryCreateInstance();
        request.Filter = GetFilters(view, outline).Append(filter).Where(x => x != null).ToList().And();
        request.Skip = 0;
        // One document, not none: the Elasticsearch provider of NEST counts past 10,000 only when a document is asked for.
        request.Take = 1;

        var response = await searchProvider.SearchAsync(KnownDocumentTypes.Product, request);

        return response?.TotalCount ?? 0;
    }

    // One page of the user's products of the store: their ids in the index's order, and how many match.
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

    // The products the storefront lists: visible, within their dates.
    public virtual IFilter GetListedFilter(DateTime now)
    {
        return storefront.GetListedFilter(now);
    }

    // Hidden: inactive, or under an inactive category.
    public virtual IFilter GetHiddenFilter()
    {
        return storefront.GetHiddenFilter();
    }

    // Not started yet, or ended.
    public virtual IFilter GetOutsideDatesFilter(DateTime now)
    {
        return storefront.GetOutsideDatesFilter(now);
    }

    public virtual IFilter GetWithinDatesFilter(DateTime now)
    {
        return storefront.GetWithinDatesFilter(now);
    }

    // outline: a category's outline in the store's catalog, "catalog/category/...", or null for the whole catalog.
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
