using System;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Data.Search.Indexing;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.SearchModule.Core.Extensions;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// The products the storefront lists, in the search index's own terms, as X-Catalog asks for them: products, not
// variations, reached from the store's catalog (__outline), visible, within their dates. Catalog cannot call X-Catalog,
// which depends on it: a solution that changes the storefront's listing overrides these methods, and every count and rule
// built on them follows.
public class StorefrontProductIndex(ISearchProvider searchProvider)
{
    public const string OutlineField = "__outline";
    public const string CatalogField = "catalog";
    public const string IsField = "is";
    public const string StatusField = "status";
    public const string StartDateField = "startdate";
    public const string EndDateField = "enddate";

    // How many products of the catalog the storefront lists: one count, whatever the catalog's size.
    public virtual async Task<long> CountListedAsync(string catalogId, DateTime now)
    {
        ArgumentException.ThrowIfNullOrEmpty(catalogId);

        return await CountAsync(new[] { GetOutlineFilter(catalogId), GetProductFilter(), GetListedFilter(now) }.And());
    }

    // How many product documents of the search index the filter matches: one query, whatever their number. Every count of
    // the index the tools give is this one.
    public virtual async Task<long> CountAsync(IFilter filter)
    {
        var request = AbstractTypeFactory<SearchRequest>.TryCreateInstance();
        request.Filter = filter;
        request.Skip = 0;
        // One document, not none: the Elasticsearch provider of NEST counts past 10,000 only when a document is asked for.
        request.Take = 1;

        var response = await searchProvider.SearchAsync(KnownDocumentTypes.Product, request);

        return response?.TotalCount ?? 0;
    }

    // The products reached from a catalog, or from a category's outline in it: "catalog/category/...".
    public virtual IFilter GetOutlineFilter(string outline)
    {
        // The index keeps outlines in lower case.
        return FiltersHelper.CreateTermFilter(OutlineField, outline.ToLowerInvariant());
    }

    // Products, not variations: customers reach a variation through its product.
    public virtual IFilter GetProductFilter()
    {
        return FiltersHelper.CreateTermFilter(IsField, "product");
    }

    // Visible and within its dates.
    public virtual IFilter GetListedFilter(DateTime now)
    {
        return new[]
        {
            FiltersHelper.CreateTermFilter(StatusField, "visible"),
            GetWithinDatesFilter(now),
        }.And();
    }

    // Hidden: inactive, or under an inactive category.
    public virtual IFilter GetHiddenFilter()
    {
        return FiltersHelper.CreateTermFilter(StatusField, "hidden");
    }

    // Not started yet, or ended.
    public virtual IFilter GetOutsideDatesFilter(DateTime now)
    {
        return FiltersHelper.CreateDateRangeFilter(StartDateField, now, null, false, true)
            .Or(FiltersHelper.CreateDateRangeFilter(EndDateField, null, now, false, true));
    }

    public virtual IFilter GetWithinDatesFilter(DateTime now)
    {
        // As the storefront and the catalog's own search ask for a date: started by now, ending after it.
        return FiltersHelper.CreateDateRangeFilter(StartDateField, null, now, false, true)
            .And(FiltersHelper.CreateDateRangeFilter(EndDateField, now, null, false, true));
    }
}
