using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    public class TermFilterBuilder : ITermFilterBuilder
    {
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
                        //Workaround VP-5872: Try to parse range filter from terms first
                        IFilter filter = ParseRangeFilter(term.Key, term.Values);
                        if (filter == null)
                        {
                            filter = term.Key.EqualsIgnoreCase("price")
                                ? CreatePriceTermFilter(term.Key, term.Values)
                                : FiltersHelper.CreateTermFilter(term.Key, term.Values);
                        }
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
                var knownValues = priceRangeFilter.Values
                    ?.Where(v => valueIds.Contains(v.Id, StringComparer.OrdinalIgnoreCase))
                    .ToArray();

                if (knownValues != null && knownValues.Any())
                {
                    var filters = knownValues
                        .Select(v => FiltersHelper.CreatePriceRangeFilter(priceRangeFilter.Currency, criteria.Pricelists, v.Lower, v.Upper, v.IncludeLower, v.IncludeUpper))
                        .Where(f => f != null)
                        .ToList();

                    result = filters.Or();
                }
                else
                {
                    var parsedFilter = ParseRangeFilter(priceRangeFilter.Key, valueIds);
                    var filters = parsedFilter?.Values
                        .Select(v => FiltersHelper.CreatePriceRangeFilter(priceRangeFilter.Currency, criteria.Pricelists, v.Lower, v.Upper, v.IncludeLower, v.IncludeUpper))
                        .Where(f => f != null)
                        .ToList();

                    result = filters != null ? filters.Or() : FiltersHelper.CreateNoMatchFilter();
                }
            }

            return result;
        }

        protected virtual IFilter ConvertRangeFilter(BrowseFilters.RangeFilter rangeFilter, IList<string> valueIds)
        {
            IFilter result;

            var knownValues = rangeFilter.Values
                ?.Where(v => valueIds.Contains(v.Id, StringComparer.OrdinalIgnoreCase))
                .ToArray();

            if (knownValues != null && knownValues.Any())
            {
                result = new RangeFilter
                {
                    FieldName = rangeFilter.Key,
                    Values = knownValues.Select(ConvertRangeFilterValue).ToArray(),
                };
            }
            else
            {
                var parsedFilter = ParseRangeFilter(rangeFilter.Key, valueIds);

                result = parsedFilter != null
                    ? new RangeFilter { FieldName = rangeFilter.Key, Values = parsedFilter.Values }
                    : FiltersHelper.CreateNoMatchFilter();
            }

            return result;
        }

        private RangeFilter ParseRangeFilter(string key, IList<string> values)
        {
            if (values.Count != 1 || _searchPhraseParser == null)
            {
                return null;
            }

            return _searchPhraseParser.Parse($"{key}:{values[0]}").Filters.OfType<RangeFilter>().FirstOrDefault();
        }

        // A price field is numeric, and search servers refuse a non-numeric term on it.
        private static IFilter CreatePriceTermFilter(string key, IList<string> values)
        {
            var numericValues = values
                .Where(x => decimal.TryParse(x, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _))
                .ToList();

            return numericValues.Count > 0
                ? FiltersHelper.CreateTermFilter(key, numericValues)
                : FiltersHelper.CreateNoMatchFilter();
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
    }
}
