using System.Linq;
using System.Threading.Tasks;
using Moq;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Data.Search.BrowseFilters;
using VirtoCommerce.CatalogModule.Data.Search.Indexing;
using Xunit;

namespace VirtoCommerce.CatalogModule.Tests
{
    [Trait("Category", "CI")]
    public class TermFilterBuilderTests : BrowseFiltersTestBase
    {
        [Theory]
        [InlineData(null, "", "")]
        [InlineData("", "", "")]
        [InlineData("Unknown:10", "Unknown:10", "")] // Unknown term produces permanent filter
        [InlineData("Color:Red", "", "Color:Red")] // Predefined attribute term produces removable filter
        [InlineData("Size:size1", "", "Size:[TO 10)")] // Predefined range term produces removable filter
        [InlineData("Unknown:10;Color:Red;Size:size1", "Unknown:10", "Color:Red;Size:[TO 10)")]
        [InlineData("Color:Pink", "", "Color:Pink")] // Predefined attribute term with unknown value produces a filter with unknown value
        [InlineData("Size:unknown", "", "ID:__no_match")] // Predefined range term with unknown value produces a filter which will not return any document
        [InlineData("Size:[1 TO 10]", "", "Size:[1 TO 10]")] // Explicit range on a predefined range facet produces removable filter
        [InlineData("Size:[abc TO def]", "", "ID:__no_match")] // Explicit range with unparseable bounds produces a filter which will not return any document
        [InlineData("Size:[10-20]", "", "ID:__no_match")] // An interval id in brackets is not a range
        [InlineData("Size:[TO]", "", "ID:__no_match")]
        [InlineData("Size:[1 TO 10] Color:Red", "", "ID:__no_match")] // The whole value must be a range
        [InlineData("Size:[1 TO 10],[20 TO 30]", "", "Size:[1 TO 10],[20 TO 30]")]
        [InlineData("Size:size1,[20 TO 30]", "", "Size:[TO 10),[20 TO 30]")]
        [InlineData("Shoe size:[1 TO 10]", "Shoe size:[1 TO 10]", "")] // The whole unknown key is the field name
        public async Task TestSimpleTerms(string terms, string expectedPermanentFilters, string expectedRemovableFilters)
        {
            var criteria = new ProductIndexedSearchCriteria
            {
                Terms = terms?.Split(';'),
            };

            var termFilterBuilder = GetTermFilterBuilder();

            var filters = await termFilterBuilder.GetTermFiltersAsync(criteria);

            var permanentFilters = string.Join(";", filters.PermanentFilters.Select(f => f.ToString()));
            Assert.Equal(expectedPermanentFilters, permanentFilters);

            var removableFilters = string.Join(";", filters.RemovableFilters.Select(kvp => kvp.Value.ToString()));
            Assert.Equal(expectedRemovableFilters, removableFilters);
        }

        [Theory]
        [InlineData("price:price1", null, null, "ID:__no_match", "")] // Price interval id with empty currency produces a filter which will not return any document
        [InlineData("price:price1", "", null, "ID:__no_match", "")] // Price interval id with empty currency produces a filter which will not return any document
        [InlineData("price:50", null, null, "price:50", "")] // Exact numeric price produces permanent attribute filter
        [InlineData("price:[10 TO 100]", "USD", "1", "", "price_usd_1:[10 TO 100]")] // Explicit range on a predefined price facet produces removable filter
        [InlineData("price:price1", "USD", null, "", "price_usd:[TO 100)")]
        [InlineData("price:price1", "USD", "", "", "price_usd:[TO 100)")]
        [InlineData("price:price1", "EUR", "", "", "price_eur:[TO 200)")] // For EUR we have different range bounds
        [InlineData("price:price1", "USD", "1", "", "price_usd_1:[TO 100)")]
        [InlineData("price:price1", "USD", "1;2", "", "(price_usd_1:[TO 100) OR (NOT(price_usd_1:(0 TO)) AND price_usd_2:[TO 100)))")]
        [InlineData("price:price1", "USD", "1;2;3", "", "(price_usd_1:[TO 100) OR (NOT(price_usd_1:(0 TO)) AND (price_usd_2:[TO 100) OR (NOT(price_usd_2:(0 TO)) AND price_usd_3:[TO 100)))))")]
        [InlineData("price:unknown", "USD", "1;2;3", "", "ID:__no_match")] // Unknown value produces a filter which will not return any document
        [InlineData("price:[abc TO 10]", "USD", null, "", "ID:__no_match")] // Explicit range with an unparseable bound produces a filter which will not return any document
        [InlineData("price:[10 TO ?]", "USD", null, "", "ID:__no_match")]
        [InlineData("price:[10 TO 20],[30 TO 40]", "USD", null, "", "(price_usd:[10 TO 20] OR price_usd:[30 TO 40])")]
        [InlineData("price:[10 TO 20], [30 TO 40]", "USD", null, "", "(price_usd:[10 TO 20] OR price_usd:[30 TO 40])")]
        [InlineData("price:", null, null, "price:", "")] // No values produce an unrestricted permanent attribute filter
        [InlineData("price:5e1", null, null, "price:5e1", "")]
        [InlineData("price:5-", null, null, "ID:__no_match", "")]
        [InlineData("price:50,[200 TO 300]", null, null, "(price:50 OR price:[200 TO 300])", "")]
        [InlineData("price:[abc TO def]", null, null, "ID:__no_match", "")]
        [InlineData("price:[TO]", null, null, "price:", "")] // Unbounded range means "has a price"
        [InlineData("price:[10 TO *]", null, null, "price:[10 TO]", "")]
        [InlineData("price:(\"10\" to 100)", null, null, "price:(10 TO 100)", "")]
        [InlineData("price:10%x2C50", null, null, "ID:__no_match", "")] // A value with an escaped comma stays whole
        [InlineData("price:[1 TO 5]%x2C[7 TO 9]", null, null, "price:[1 TO 5],[7 TO 9]", "")]
        public async Task TestPriceTerms(string terms, string currency, string pricelists, string expectedPermanentFilters, string expectedRemovableFilters)
        {
            var criteria = new ProductIndexedSearchCriteria
            {
                Terms = terms?.Split(';'),
                Currency = currency,
                Pricelists = pricelists?.Split(';'),
            };

            var termFilterBuilder = GetTermFilterBuilder();

            var filters = await termFilterBuilder.GetTermFiltersAsync(criteria);

            var permanentFilters = string.Join(";", filters.PermanentFilters.Select(f => f.ToString()));
            Assert.Equal(expectedPermanentFilters, permanentFilters);

            var removableFilters = string.Join(";", filters.RemovableFilters.Select(kvp => kvp.Value.ToString()));
            Assert.Equal(expectedRemovableFilters, removableFilters);
        }

        // Tags term produces permanent filters
        [Theory]
        [InlineData("tags:unknown", null, null, "ID:__no_match", "")] // Unknown value produces a filter which will not return any document
        [InlineData("tags:Red", null, null, "Color:Red", "")]
        [InlineData("tags:red", null, null, "Color:Red", "")] // Values are matched ignoring case
        [InlineData("tags:size1", null, null, "Size:[TO 10)", "")]
        [InlineData("tags:price1", null, null, "ID:__no_match", "")] // Price value with empty currency produces a filter which will not return any document
        [InlineData("tags:price1", "USD", null, "price_usd:[TO 100)", "")]
        [InlineData("tags:price1", "EUR", null, "price_eur:[TO 200)", "")] // For EUR we have different range bounds
        [InlineData("tags:price1", "USD", "1", "price_usd_1:[TO 100)", "")]
        [InlineData("tags:price1", "USD", "1;2", "(price_usd_1:[TO 100) OR (NOT(price_usd_1:(0 TO)) AND price_usd_2:[TO 100)))", "")]
        [InlineData("tags:price1", "USD", "1;2;3", "(price_usd_1:[TO 100) OR (NOT(price_usd_1:(0 TO)) AND (price_usd_2:[TO 100) OR (NOT(price_usd_2:(0 TO)) AND price_usd_3:[TO 100)))))", "")]
        public async Task TestTagsTerms(string terms, string currency, string pricelists, string expectedPermanentFilters, string expectedRemovableFilters)
        {
            var criteria = new ProductIndexedSearchCriteria
            {
                Terms = terms?.Split(';'),
                Currency = currency,
                Pricelists = pricelists?.Split(';'),
            };

            var termFilterBuilder = GetTermFilterBuilder();

            var filters = await termFilterBuilder.GetTermFiltersAsync(criteria);

            var permanentFilters = string.Join(";", filters.PermanentFilters.Select(f => f.ToString()));
            Assert.Equal(expectedPermanentFilters, permanentFilters);

            var removableFilters = string.Join(";", filters.RemovableFilters.Select(kvp => kvp.Value.ToString()));
            Assert.Equal(expectedRemovableFilters, removableFilters);
        }

        [Fact]
        public async Task TestTagsTerms_ExactCaseWinsOverIgnoreCase()
        {
            var browseFilterService = new Mock<IBrowseFilterService>();
            browseFilterService
                .Setup(x => x.GetBrowseFiltersAsync(It.IsAny<ProductIndexedSearchCriteria>()))
                .ReturnsAsync(
                [
                    new AttributeFilter { Key = "Lower", Values = [new AttributeFilterValue { Id = "red" }] },
                    new AttributeFilter { Key = "Exact", Values = [new AttributeFilterValue { Id = "Red" }] },
                ]);
            var termFilterBuilder = new TermFilterBuilder(browseFilterService.Object, GetSearchPhraseParser());

            var filters = await termFilterBuilder.GetTermFiltersAsync(new ProductIndexedSearchCriteria { Terms = ["tags:Red"] });

            Assert.Equal("Exact:Red", string.Join(";", filters.PermanentFilters.Select(f => f.ToString())));
        }

        [Fact]
        public async Task TestFacetWithIndexFieldName_FiltersByIndexField()
        {
            var browseFilterService = new Mock<IBrowseFilterService>();
            browseFilterService
                .Setup(x => x.GetBrowseFiltersAsync(It.IsAny<ProductIndexedSearchCriteria>()))
                .ReturnsAsync(
                [
                    new RangeFilter { Key = "Weight", IndexFieldName = "Weight-lb", Values = [new RangeFilterValue { Id = "under-10", Upper = "10" }] },
                    new AttributeFilter { Key = "Length", IndexFieldName = "Length-ft" },
                ]);
            var termFilterBuilder = new TermFilterBuilder(browseFilterService.Object, GetSearchPhraseParser());

            var filters = await termFilterBuilder.GetTermFiltersAsync(new ProductIndexedSearchCriteria { Terms = ["Weight:under-10", "Length:5"] });

            Assert.Equal("Weight=Weight-lb:[TO 10);Length=Length-ft:5", string.Join(";", filters.RemovableFilters.Select(kvp => $"{kvp.Key}={kvp.Value}")));
        }

        [Theory]
        [InlineData(new[] { "Color" }, null)]
        [InlineData(null, new[] { "Weight" })]
        public async Task TestFacetLeftOutByRequest_FiltersByIndexField(string[] includeAggregations, string[] excludeAggregations)
        {
            var browseFilterService = new Mock<BrowseFilterService>(null) { CallBase = true };
            browseFilterService
                .Setup(x => x.GetStoreAggregationsAsync(It.IsAny<string>()))
                .ReturnsAsync([new AttributeFilter { Key = "Weight", IndexFieldName = "Weight-lb" }]);
            var termFilterBuilder = new TermFilterBuilder(browseFilterService.Object, GetSearchPhraseParser());
            var criteria = new ProductIndexedSearchCriteria
            {
                Terms = ["Weight:5"],
                IncludeAggregations = includeAggregations,
                ExcludeAggregations = excludeAggregations,
            };

            var filters = await termFilterBuilder.GetTermFiltersAsync(criteria);

            Assert.Equal("Weight-lb:5", string.Join(";", filters.RemovableFilters.Select(kvp => kvp.Value.ToString())));
            Assert.Equal(includeAggregations, criteria.IncludeAggregations);
            Assert.Equal(excludeAggregations, criteria.ExcludeAggregations);
        }
    }
}
