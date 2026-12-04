using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.Repositories;
using VirtoCommerce.CatalogModule.Data.Search.Indexing;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.SearchModule.Core.Extensions;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// What a removal deletes, counted before it runs: a category's subtree, products, properties and links by indexed keys in
// the database, the products a dictionary value is set on by the value's id, and the products that show a value of a
// property in the search index, which counts by the property's name at any catalog size. No count reads a catalog's
// products in full.
public class CatalogRemovalCounter(
    Func<ICatalogRepository> repositoryFactory,
    ISearchProvider searchProvider,
    IOptions<SearchOptions> searchOptions,
    ILogger<CatalogRemovalCounter> logger)
{
    public const string CatalogField = StorefrontProductIndex.CatalogField;

    // The split point of the "any value" filters: two half-open ranges around one value cover every value, and every
    // search provider answers ranges the same way.
    public const string NumberPivot = "0";
    public const string DatePivot = "2000-01-01T00:00:00Z";

    // The search providers whose wildcard filter matches any text value, by their configured and their class names. The
    // others drop it, or refuse it, so a text property is not counted there.
    private static readonly string[] _wildcardProviders =
    [
        "Lucene", "LuceneSearchProvider",
        "ElasticSearch", "ElasticSearchProvider",
        "ElasticSearch8", "ElasticSearch8Provider",
        "ElasticSearch9", "ElasticSearch9Provider",
    ];

    public virtual async Task<CategoryRemovalLoss> CountCategoryRemovalAsync(string categoryId)
    {
        using var repository = repositoryFactory();

        var loss = AbstractTypeFactory<CategoryRemovalLoss>.TryCreateInstance();
        loss.CategoryIds = new[] { categoryId }
            .Concat(await repository.GetAllChildrenCategoriesIdsAsync([categoryId]))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ids = loss.CategoryIds;

        // As the removal deletes them: the items filed under the subtree, of any catalog, and the variations of those.
        loss.Products = await CountByAsync(repository.Items
            .Where(x => ids.Contains(x.CategoryId) && x.ParentId == null)
            .Select(x => x.CatalogId));
        loss.Variations = await CountByAsync(repository.Items
            .Where(x => x.ParentId != null && (ids.Contains(x.CategoryId) || repository.Items.Any(p => p.Id == x.ParentId && ids.Contains(p.CategoryId))))
            .Select(x => x.CatalogId));
        loss.Properties = await repository.Properties
            .Where(x => ids.Contains(x.CategoryId))
            .Select(x => x.Name)
            .ToListAsync();
        // The catalog a link goes into, as the storefront follows it (ProductSetupService.IntoCatalog, the platform's
        // outlines): its target category's catalog, whatever target catalog the link names (the API saves any), and the
        // target catalog for a link into a catalog's root.
        loss.LinksOut = await CountByAsync(repository.CategoryLinks
            .Where(x => ids.Contains(x.SourceCategoryId))
            .Select(x => x.TargetCategoryId == null ? x.TargetCatalogId : x.TargetCategory.CatalogId));
        loss.LinksIn = await CountByAsync(repository.CategoryLinks
            .Where(x => ids.Contains(x.TargetCategoryId))
            .Select(x => x.SourceCategory.CatalogId));
        loss.ProductLinks = await CountByAsync(repository.CategoryItemRelations
            .Where(x => ids.Contains(x.CategoryId))
            .Select(x => x.CatalogItem.CatalogId));

        return loss;
    }

    // How many products and variations each dictionary value is set on, by the value's id.
    public virtual async Task<IDictionary<string, int>> CountValueUsageAsync(IList<string> dictionaryItemIds)
    {
        if (dictionaryItemIds.IsNullOrEmpty())
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        using var repository = repositoryFactory();

        var counts = await repository.PropertyValues
            .Where(x => dictionaryItemIds.Contains(x.DictionaryItemId) && x.ItemId != null)
            .GroupBy(x => x.DictionaryItemId)
            .Select(x => new { x.Key, Count = x.Select(value => value.ItemId).Distinct().Count() })
            .ToListAsync();

        return counts.ToDictionary(x => x.Key, x => x.Count, StringComparer.OrdinalIgnoreCase);
    }

    // How many products and variations of the catalog show a value of the property in the search index, which keeps a
    // property's values under its name in lower case. Null when it cannot be counted exactly here: the search provider
    // cannot ask for "any value" of this type, or products of other catalogs are linked into the catalog, which the index
    // lists under it too. A boolean counts the products that show true: the index keeps false and no value alike.
    public virtual async Task<long?> CountIndexedValuesAsync(string catalogId, Property property)
    {
        var filter = GetHasValueFilter(property);

        if (filter == null || await HasLinksFromOtherCatalogsAsync(catalogId))
        {
            return null;
        }

        var request = AbstractTypeFactory<SearchRequest>.TryCreateInstance();
        request.Filter = new[] { FiltersHelper.CreateTermFilter(CatalogField, catalogId), filter }.And();
        request.Skip = 0;
        // The Elasticsearch provider of NEST counts past 10,000 only when a document is asked for.
        request.Take = 1;

        try
        {
            var response = await searchProvider.SearchAsync(KnownDocumentTypes.Product, request);

            return response?.TotalCount;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A provider that refuses the filter leaves the figure out; the preview says so.
            logger.LogWarning(ex, "The search index could not count the values of property {PropertyName} in catalog {CatalogId}.", property.Name, catalogId);

            return null;
        }
    }

    // "Has any value" for the property's type, as the search providers answer it, or null for a type the active provider
    // cannot count: numbers and dates by two ranges around one value, a boolean by true, a text by a wildcard on the
    // providers that keep texts as terms.
    protected virtual IFilter GetHasValueFilter(Property property)
    {
        var field = property.Name.ToLowerInvariant();

        return property.ValueType switch
        {
            PropertyValueType.Number or PropertyValueType.Integer or PropertyValueType.Measure => CreateSplitRange(field, NumberPivot),
            PropertyValueType.DateTime => CreateSplitRange(field, DatePivot),
            PropertyValueType.Boolean => FiltersHelper.CreateTermFilter(field, "true"),
            PropertyValueType.ShortText or PropertyValueType.LongText or PropertyValueType.Html or PropertyValueType.Color
                when _wildcardProviders.ContainsIgnoreCase(GetProviderName()) => new WildCardTermFilter { FieldName = field, Value = "*" },
            _ => null,
        };
    }

    protected virtual string GetProviderName()
    {
        return searchProvider.GetProviderName(KnownDocumentTypes.Product, searchOptions.Value?.Provider);
    }

    // Products of other catalogs linked into the catalog, or its categories linked from other catalogs: the index lists
    // their products under this catalog too. A link goes into the catalog as the storefront follows it
    // (ProductSetupService.IntoCatalog): into one of its categories, whatever target catalog the link names, or into its
    // root by the target catalog.
    protected virtual async Task<bool> HasLinksFromOtherCatalogsAsync(string catalogId)
    {
        using var repository = repositoryFactory();

        return await repository.CategoryLinks.AnyAsync(x => x.SourceCategory.CatalogId != catalogId &&
                ((x.TargetCategoryId == null && x.TargetCatalogId == catalogId) || (x.TargetCategoryId != null && x.TargetCategory.CatalogId == catalogId)))
            || await repository.CategoryItemRelations.AnyAsync(x => x.CatalogItem.CatalogId != catalogId &&
                ((x.CategoryId == null && x.CatalogId == catalogId) || (x.CategoryId != null && x.Category.CatalogId == catalogId)));
    }

    protected virtual RangeFilter CreateSplitRange(string field, string pivot)
    {
        var atOrAbove = AbstractTypeFactory<RangeFilterValue>.TryCreateInstance();
        atOrAbove.Lower = pivot;
        atOrAbove.IncludeLower = true;

        var below = AbstractTypeFactory<RangeFilterValue>.TryCreateInstance();
        below.Upper = pivot;
        below.IncludeUpper = false;

        return new RangeFilter { FieldName = field, Values = [atOrAbove, below] };
    }

    // Counts by key; a row without a key is not counted: a link into a catalog's root saved through the API may have no
    // target catalog id.
    protected virtual async Task<IDictionary<string, int>> CountByAsync(IQueryable<string> keys)
    {
        var counts = await keys
            .Where(x => x != null)
            .GroupBy(x => x)
            .Select(x => new { x.Key, Count = x.Count() })
            .ToListAsync();

        return counts.ToDictionary(x => x.Key, x => x.Count, StringComparer.OrdinalIgnoreCase);
    }
}
