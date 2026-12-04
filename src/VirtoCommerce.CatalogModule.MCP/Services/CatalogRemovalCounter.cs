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

// Counted by indexed keys and in the search index, so no count reads a catalog's products in full.
public class CatalogRemovalCounter(
    Func<ICatalogRepository> repositoryFactory,
    ISearchProvider searchProvider,
    StorefrontProductIndex index,
    IOptions<SearchOptions> searchOptions,
    ILogger<CatalogRemovalCounter> logger)
{
    public const string CatalogField = StorefrontProductIndex.CatalogField;

    // Two half-open ranges around one value cover every value, and every search provider answers ranges the same way.
    public const string NumberPivot = "0";
    public const string DatePivot = "2000-01-01T00:00:00Z";

    // Providers whose wildcard matches any text value; the others drop or refuse it, so a text is not counted there.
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
        // As the storefront follows a link (ProductSetupService.IntoCatalog): its target category's catalog,
        // whatever target catalog it names (the API saves any).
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

    // Null when it cannot be exact: the provider cannot ask for "any value" of the type, or products of other catalogs
    // are linked in. A boolean counts true: the index keeps false and no value alike.
    public virtual async Task<long?> CountIndexedValuesAsync(string catalogId, Property property)
    {
        var filter = GetHasValueFilter(property);

        if (filter == null || await HasLinksFromOtherCatalogsAsync(catalogId))
        {
            return null;
        }

        try
        {
            return await index.CountAsync(new[] { FiltersHelper.CreateTermFilter(CatalogField, catalogId), filter }.And());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A provider that refuses the filter leaves the figure out; the preview says so.
            logger.LogWarning(ex, "The search index could not count the values of property {PropertyName} in catalog {CatalogId}.", property.Name, catalogId);

            return null;
        }
    }

    // Null for a type the active provider cannot count.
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

    // The index lists linked products under this catalog too; links are followed as the storefront does (IntoCatalog).
    protected virtual async Task<bool> HasLinksFromOtherCatalogsAsync(string catalogId)
    {
        using var repository = repositoryFactory();

        return await repository.CategoryLinks
                .Where(x => x.SourceCategory.CatalogId != catalogId)
                .AnyAsync(x => (x.TargetCategoryId == null && x.TargetCatalogId == catalogId) || (x.TargetCategoryId != null && x.TargetCategory.CatalogId == catalogId))
            || await repository.CategoryItemRelations
                .Where(x => x.CatalogItem.CatalogId != catalogId)
                .AnyAsync(x => (x.CategoryId == null && x.CatalogId == catalogId) || (x.CategoryId != null && x.Category.CatalogId == catalogId));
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

    // A row without a key is skipped: a link into a catalog's root saved through the API may lack its target catalog.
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
