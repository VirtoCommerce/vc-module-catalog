using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.Data.Search.BrowseFilters;

// The back office's API and the store setup both convert through it, so they save the same filters. Created by
// AbstractTypeFactory, so a solution overrides it with a subclass.
public class BrowseFilterConverter
{
    public const string AttributeType = "Attribute";
    public const string RangeType = "Range";
    public const string PriceRangeType = "PriceRange";

    // The index fields the back office offers as value filters, with size 0.
    public virtual IList<string> GetIndexKeys()
    {
        return ["__outline", "__outline_named", "__path"];
    }

    public virtual string GetPriceRowName(string currency)
    {
        return $"Price {currency}";
    }

    public virtual IList<IBrowseFilter> ToFilters(IEnumerable<AggregationProperty> rows, IEnumerable<Property> catalogProperties, IEnumerable<string> storeLanguages, int defaultSize)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var properties = catalogProperties?.ToList() ?? [];
        var languages = storeLanguages?.ToList() ?? [];
        var allRows = new List<AggregationProperty>();

        foreach (var row in rows)
        {
            var copy = row.CloneTyped();
            copy.Size ??= defaultSize;
            allRows.Add(copy);
            allRows.AddRange(GetLanguageRows(copy, properties, languages));
        }

        // Filter names must be unique.
        // Keep the selected properties order.
        return allRows
            .Where(p => p.IsSelected)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select((g, i) => ToFilter(g.First(), i))
            .Where(f => f != null)
            .ToArray();
    }

    public virtual AggregationProperty ToRow(IBrowseFilter filter)
    {
        return filter switch
        {
            AttributeFilter attributeFilter => new AggregationProperty
            {
                IsSelected = true,
                Type = AttributeType,
                Name = attributeFilter.Key,
                Values = attributeFilter.Values?.Select(v => v.Id).OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToArray() ?? [],
                Size = attributeFilter.FacetSize,
                MeasureId = attributeFilter.MeasureId,
                UnitOfMeasureId = attributeFilter.UnitOfMeasureId,
                IndexFieldName = attributeFilter.IndexFieldName,
                TermValuesSortingType = attributeFilter.TermValuesSortingType,
            },
            RangeFilter rangeFilter => new AggregationProperty
            {
                IsSelected = true,
                Type = RangeType,
                Name = rangeFilter.Key,
                Values = GetRangeBounds(rangeFilter.Values),
                MeasureId = rangeFilter.MeasureId,
                UnitOfMeasureId = rangeFilter.UnitOfMeasureId,
                IndexFieldName = rangeFilter.IndexFieldName,
            },
            PriceRangeFilter priceRangeFilter => new AggregationProperty
            {
                IsSelected = true,
                Type = PriceRangeType,
                Name = GetPriceRowName(priceRangeFilter.Currency),
                Values = GetRangeBounds(priceRangeFilter.Values),
                Currency = priceRangeFilter.Currency,
            },
            _ => null,
        };
    }

    // Culture-specific copies of the row for multivalue, multilanguage, non-dictionary properties, to allow future
    // facet filtering. Look for details at PT-3044, VP-7549.
    protected virtual IList<AggregationProperty> GetLanguageRows(AggregationProperty row, IList<Property> catalogProperties, IList<string> storeLanguages)
    {
        var catalogProperty = catalogProperties.FirstOrDefault(x => x.Name == row.Name);

        if (catalogProperty == null || catalogProperty.Dictionary || !catalogProperty.Multilanguage)
        {
            return [];
        }

        return storeLanguages
            .Select(lang =>
            {
                var languageRow = row.CloneTyped();
                languageRow.Name = $"{languageRow.Name}_{lang.ToLowerInvariant()}";
                return languageRow;
            })
            .ToList();
    }

    protected virtual IBrowseFilter ToFilter(AggregationProperty property, int order)
    {
        // A range filter without ranges keeps no values (null), as the browse-filters API has always saved it.
        var ranges = property.Type is RangeType or PriceRangeType
            ? GetRangeFilterValues(property.Values, property.Type == PriceRangeType)
            : [];
        var rangeValues = ranges.Length > 0 ? ranges : null;

        return property.Type switch
        {
            AttributeType => new AttributeFilter
            {
                Order = order,
                Key = property.Name,
                MeasureId = property.MeasureId,
                UnitOfMeasureId = property.UnitOfMeasureId,
                IndexFieldName = property.IndexFieldName,
                FacetSize = property.Size,
                TermValuesSortingType = property.TermValuesSortingType,
                Values = property.Values?.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).Select(v => new AttributeFilterValue { Id = v }).ToArray(),
            },
            RangeType => new RangeFilter
            {
                Order = order,
                Key = property.Name,
                MeasureId = property.MeasureId,
                UnitOfMeasureId = property.UnitOfMeasureId,
                IndexFieldName = property.IndexFieldName,
                Values = rangeValues,
            },
            PriceRangeType => new PriceRangeFilter
            {
                Order = order,
                Currency = property.Currency,
                Values = rangeValues,
            },
            _ => null,
        };
    }

    protected virtual IList<string> GetRangeBounds(IEnumerable<RangeFilterValue> values)
    {
        return SortStringsAsNumbers(values?.SelectMany(v => new[] { v.Lower, v.Upper }))?.ToArray();
    }

    protected virtual RangeFilterValue[] GetRangeFilterValues(IList<string> bounds, bool isPriceRange = false)
    {
        if (bounds.IsNullOrEmpty())
        {
            return [];
        }

        var result = new List<RangeFilterValue>();

        var sortedBounds = SortStringsAsNumbers(bounds).ToList();
        sortedBounds.Add(null);

        string previousBound = null;
        var isFirstRange = true;

        foreach (var bound in sortedBounds)
        {
            // Don't add a range for negative prices if first bound is 0
            if (!isPriceRange || !isFirstRange || bound != "0")
            {
                var value = new RangeFilterValue
                {
                    Id = GetRangeId(isFirstRange, bound, previousBound),
                    Lower = previousBound,
                    Upper = bound,
                    // Exclude 0 as lower bound for price range if first bound is 0
                    IncludeLower = !isPriceRange || !isFirstRange || previousBound != "0",
                    IncludeUpper = false,
                };

                result.Add(value);
                isFirstRange = false;
            }

            previousBound = bound;
        }

        return result.ToArray();
    }

    protected virtual string GetRangeId(bool isFirstRange, string bound, string previousBound)
    {
        if (isFirstRange)
        {
            return $"under-{bound}";
        }

        return bound != null
            ? $"{previousBound}-{bound}"
            : $"over-{previousBound}";
    }

    protected virtual IEnumerable<string> SortStringsAsNumbers(IEnumerable<string> strings)
    {
        return strings
            ?.Where(b => !string.IsNullOrEmpty(b))
            .Select(b => decimal.Parse(b, NumberStyles.Float, CultureInfo.InvariantCulture))
            .OrderBy(b => b)
            .Distinct()
            .Select(b => b.ToString(CultureInfo.InvariantCulture));
    }
}
