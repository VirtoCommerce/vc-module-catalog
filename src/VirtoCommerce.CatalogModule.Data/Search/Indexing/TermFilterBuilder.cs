using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Data.Search.BrowseFilters;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.SearchModule.Core.Extensions;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;
using RangeFilter = VirtoCommerce.SearchModule.Core.Model.RangeFilter;
using RangeFilterValue = VirtoCommerce.SearchModule.Core.Model.RangeFilterValue;

namespace VirtoCommerce.CatalogModule.Data.Search.Indexing
{
    public partial class TermFilterBuilder : ITermFilterBuilder
    {
        [GeneratedRegex(@"^[\[(]\s*(?:(?<lower>""[^""]*""|[^\s""\[\]()]+)\s+)?(?:TO|to)(?:\s+(?<upper>""[^""]*""|[^\s""\[\]()]+))?\s*[\])]$")]
        private static partial Regex ExplicitRangeRegex();

        private readonly IBrowseFilterService _browseFilterService;
        private readonly ISearchPhraseParser _searchPhraseParser;

        public TermFilterBuilder(IBrowseFilterService browseFilterService, ISearchPhraseParser searchPhraseParser)
        {
            _browseFilterService = browseFilterService;
            _searchPhraseParser = searchPhraseParser;
        }

        public virtual async Task<FiltersContainer> GetTermFiltersAsync(ProductIndexedSearchCriteria criteria)
        {
            var result = new FiltersContainer();

            var terms = criteria.GetTerms();
            if (terms.Any())
            {
                var browseFilters = await _browseFilterService.GetBrowseFiltersAsync(criteria);

                var filtersAndValues = browseFilters
                    ?.Select(f => new { Filter = f, Values = f.GetValues() })
                    .ToList();

                foreach (var term in terms)
                {
                    var browseFilter = browseFilters?.SingleOrDefault(x => x.Key.EqualsIgnoreCase(term.Key));

                    // Handle special filter term with a key = "tags", it contains just values and we need to determine which filter to use
                    if (browseFilter == null && term.Key == "tags")
                    {
                        foreach (var termValue in term.Values)
                        {
                            // Try to find filter by value
                            var filterAndValues = filtersAndValues?.FirstOrDefault(x => x.Values?.Any(v => v.Id.Equals(termValue)) == true)
                                ?? filtersAndValues?.FirstOrDefault(x => x.Values?.Any(v => v.Id.EqualsIgnoreCase(termValue)) == true);
                            if (filterAndValues != null)
                            {
                                var filter = ConvertBrowseFilter(filterAndValues.Filter, term.Values, criteria);
                                result.PermanentFilters.Add(filter);
                            }
                            else
                            {
                                result.PermanentFilters.Add(FiltersHelper.CreateNoMatchFilter());
                            }
                        }
                    }
                    else if (browseFilter != null) // Predefined filter
                    {
                        var filter = ConvertBrowseFilter(browseFilter, term.Values, criteria);
                        result.RemovableFilters.Add(new KeyValuePair<string, IFilter>(browseFilter.Key, filter));
                    }
                    else // Custom term
                    {
                        var filter = term.Key.EqualsIgnoreCase("price")
                            ? CreateCustomPriceFilter(term.Key, term.Values)
                            : CreateCustomFilter(term.Key, term.Values);
                        result.PermanentFilters.Add(filter);
                    }
                }
            }

            return result;
        }


        protected virtual IFilter ConvertBrowseFilter(IBrowseFilter filter, IList<string> valueIds, ProductIndexedSearchCriteria criteria)
        {
            IFilter result = null;

            if (filter != null && valueIds != null)
            {
                var attributeFilter = filter as AttributeFilter;
                var rangeFilter = filter as BrowseFilters.RangeFilter;
                var priceRangeFilter = filter as PriceRangeFilter;

                if (attributeFilter != null)
                {
                    result = ConvertAttributeFilter(attributeFilter, valueIds);
                }
                else if (rangeFilter != null)
                {
                    result = ConvertRangeFilter(rangeFilter, valueIds);
                }
                else if (priceRangeFilter != null)
                {
                    result = ConvertPriceRangeFilter(priceRangeFilter, valueIds, criteria);
                }
            }

            return result;
        }

        protected virtual IFilter ConvertAttributeFilter(AttributeFilter attributeFilter, IList<string> valueIds)
        {
            var knownValues = attributeFilter.Values
                ?.Where(v => valueIds.Contains(v.Id, StringComparer.OrdinalIgnoreCase))
                .Select(v => v.Id)
                .ToArray();

            var result = new TermFilter
            {
                FieldName = attributeFilter.Key,
                Values = knownValues != null && knownValues.Any() ? knownValues : valueIds,
            };

            return result;
        }

        protected virtual IFilter ConvertPriceRangeFilter(PriceRangeFilter priceRangeFilter, IList<string> valueIds, ProductIndexedSearchCriteria criteria)
        {
            IFilter result = null;

            if (string.IsNullOrEmpty(criteria.Currency) || priceRangeFilter.Currency.EqualsIgnoreCase(criteria.Currency))
            {
                var ids = SplitUnknownValueIds(priceRangeFilter.Values, valueIds);
                var knownValues = GetKnownValues(priceRangeFilter.Values, ids);

                result = knownValues
                    .Select(v => FiltersHelper.CreateRangeFilterValue(v.Lower, v.Upper, v.IncludeLower, v.IncludeUpper))
                    .Concat(GetBoundedRanges(knownValues, ids))
                    .Select(v => FiltersHelper.CreatePriceRangeFilter(priceRangeFilter.Currency, criteria.Pricelists, v.Lower, v.Upper, v.IncludeLower, v.IncludeUpper))
                    .Or() ?? FiltersHelper.CreateNoMatchFilter();
            }

            return result;
        }

        protected virtual IFilter ConvertRangeFilter(BrowseFilters.RangeFilter rangeFilter, IList<string> valueIds)
        {
            var ids = SplitUnknownValueIds(rangeFilter.Values, valueIds);
            var knownValues = GetKnownValues(rangeFilter.Values, ids);

            var ranges = knownValues
                .Select(ConvertRangeFilterValue)
                .Concat(GetBoundedRanges(knownValues, ids))
                .ToArray();

            return CreateRangeFilter(rangeFilter.Key, ranges) ?? FiltersHelper.CreateNoMatchFilter();
        }

        protected virtual RangeFilterValue ConvertRangeFilterValue(BrowseFilters.RangeFilterValue rangeFilterValue)
        {
            return new RangeFilterValue
            {
                Lower = rangeFilterValue.Lower,
                Upper = rangeFilterValue.Upper,
                IncludeLower = rangeFilterValue.IncludeLower,
                IncludeUpper = rangeFilterValue.IncludeUpper,
            };
        }

        private IFilter CreateCustomFilter(string key, IList<string> values)
        {
            //Workaround VP-5872: Try to parse range filter from terms first
            var rangeFilter = values.Count == 1 ? ParseRangeFilter(key, values[0]) : null;

            return rangeFilter ?? FiltersHelper.CreateTermFilter(key, values);
        }

        private IFilter CreateCustomPriceFilter(string key, IList<string> values)
        {
            if (values.Count == 0)
            {
                return FiltersHelper.CreateTermFilter(key, values);
            }

            var pieces = values.SelectMany(x => x.Split(',')).ToArray();

            // A price field is numeric, and search servers refuse a non-numeric term on it.
            var numbers = pieces.Where(IsNumber).ToArray();
            var termFilter = numbers.Length > 0 ? FiltersHelper.CreateTermFilter(key, numbers) : null;
            var rangeFilter = CreateRangeFilter(key, GetExplicitRanges(pieces).ToArray());

            return termFilter.Or(rangeFilter) ?? FiltersHelper.CreateNoMatchFilter();
        }

        private static IFilter CreateRangeFilter(string fieldName, RangeFilterValue[] ranges)
        {
            return ranges.Length > 0
                ? new RangeFilter { FieldName = fieldName, Values = ranges }
                : null;
        }

        // An escaped comma may separate ranges, but may also be a part of a configured id.
        private static string[] SplitUnknownValueIds(BrowseFilters.RangeFilterValue[] values, IList<string> valueIds)
        {
            return valueIds
                .SelectMany(id => values?.Any(v => v.Id.EqualsIgnoreCase(id)) == true ? [id] : id.Split(','))
                .ToArray();
        }

        private static BrowseFilters.RangeFilterValue[] GetKnownValues(BrowseFilters.RangeFilterValue[] values, IList<string> valueIds)
        {
            return values?.Where(v => valueIds.ContainsIgnoreCase(v.Id)).ToArray() ?? [];
        }

        private static IEnumerable<RangeFilterValue> GetBoundedRanges(BrowseFilters.RangeFilterValue[] knownValues, IList<string> valueIds)
        {
            var unknownValueIds = valueIds.Except(knownValues.Select(v => v.Id), StringComparer.OrdinalIgnoreCase);

            return GetExplicitRanges(unknownValueIds).Where(x => x.Lower != null || x.Upper != null);
        }

        private static IEnumerable<RangeFilterValue> GetExplicitRanges(IEnumerable<string> values)
        {
            return values
                .Select(ParseExplicitRange)
                .Where(x => x != null);
        }

        private static RangeFilterValue ParseExplicitRange(string value)
        {
            var range = value.Trim();
            var match = ExplicitRangeRegex().Match(range);
            if (!match.Success)
            {
                return null;
            }

            var lower = GetBound(match.Groups["lower"]);
            var upper = GetBound(match.Groups["upper"]);

            // Some search providers read an unparseable bound as an open one, so such a range would match every product that has the field.
            if ((lower != null && !IsNumber(lower)) || (upper != null && !IsNumber(upper)))
            {
                return null;
            }

            return FiltersHelper.CreateRangeFilterValue(lower, upper, range.StartsWith('['), range.EndsWith(']'));
        }

        private static string GetBound(Group group)
        {
            return group.Success ? group.Value.Trim('"') : null;
        }

        private RangeFilter ParseRangeFilter(string key, string value)
        {
            return _searchPhraseParser?.Parse($"{QuoteKey(key)}:{value}").Filters.OfType<RangeFilter>().FirstOrDefault();
        }

        // The parser takes only the last word of an unquoted key as the field name.
        private static string QuoteKey(string key)
        {
            var name = key.Trim();

            return name.Any(char.IsWhiteSpace) && !name.StartsWith('"')
                ? $"\"{name.Replace("\\", "\\\\").Replace("\"", "\\\"")}\""
                : key;
        }

        private static bool IsNumber(string value)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number);
        }
    }
}
