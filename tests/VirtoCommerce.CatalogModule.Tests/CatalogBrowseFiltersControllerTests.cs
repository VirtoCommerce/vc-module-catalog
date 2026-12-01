using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Moq;
using VirtoCommerce.CatalogModule.Core;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Search.BrowseFilters;
using VirtoCommerce.CatalogModule.Web.Controllers.Api;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using Xunit;

namespace VirtoCommerce.CatalogModule.Tests;

// The store's filters as the back office reads and saves them (the aggregation properties): these tests pin what REST
// does, so the conversion it shares with the store setup's filters keeps it.
[Trait("Category", "Unit")]
public class CatalogBrowseFiltersControllerTests
{
    private const string StoreId = "eu-store";
    private const string CatalogId = "eu-catalog";
    private const string AttributeType = "Attribute";
    private const string RangeType = "Range";
    private const string PriceRangeType = "PriceRange";

    private readonly Mock<IBrowseFilterService> _browseFilterService = new();
    private readonly List<Property> _properties = [];
    private Store _store = new() { Id = StoreId, Catalog = CatalogId, Languages = ["en-US", "de-DE"], Currencies = ["USD", "EUR"] };

    // The filters the store has, as the service reads them, and the ones the controller saves.
    private IList<IBrowseFilter> _storeFilters;
    private IList<IBrowseFilter> _saved;

    public CatalogBrowseFiltersControllerTests()
    {
        _browseFilterService
            .Setup(x => x.GetStoreAggregationsAsync(StoreId))
            .ReturnsAsync(() => _storeFilters);
        _browseFilterService
            .Setup(x => x.SaveStoreAggregationsAsync(StoreId, It.IsAny<IList<IBrowseFilter>>()))
            .Callback((string _, IList<IBrowseFilter> filters) => _saved = filters)
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task SetAggregationProperties_AStoreThatDoesNotExist_SavesNothing()
    {
        //Arrange
        _store = null;

        //Act
        var result = await CreateController().SetAggregationProperties(StoreId, [CreateRow("Color")]);

        //Assert
        Assert.IsType<NoContentResult>(result);
        _browseFilterService.Verify(x => x.SaveStoreAggregationsAsync(It.IsAny<string>(), It.IsAny<IList<IBrowseFilter>>()), Times.Never);
    }

    // Only the selected rows become filters, in their order; a name sent twice, in any case, keeps its first row.
    [Fact]
    public async Task SetAggregationProperties_SavesTheSelectedRows_InTheirOrder_EachNameOnce()
    {
        //Arrange
        var duplicate = CreateRow("color");
        duplicate.Size = 5;
        var notSelected = CreateRow("Brand");
        notSelected.IsSelected = false;

        //Act
        await CreateController().SetAggregationProperties(StoreId, [CreateRow("Color"), notSelected, CreateRow("Size"), duplicate, CreateRow("Material")]);

        //Assert
        Assert.Equal([("Color", 0), ("Size", 1), ("Material", 2)], _saved.Select(x => (x.Key, x.Order)));
        Assert.Equal(25, ((AttributeFilter)_saved[0]).FacetSize);
    }

    // A row without a size gets the default aggregation size of the settings; a size sent stays, 0 too.
    [Fact]
    public async Task SetAggregationProperties_ARowWithoutASize_GetsTheDefaultAggregationSize()
    {
        //Arrange
        var zero = CreateRow("Size");
        zero.Size = 0;
        var ten = CreateRow("Material");
        ten.Size = 10;

        //Act
        await CreateController().SetAggregationProperties(StoreId, [CreateRow("Color"), zero, ten]);

        //Assert
        Assert.Equal([25, 0, 10], _saved.Cast<AttributeFilter>().Select(x => x.FacetSize));
    }

    // A value filter carries the row's fields, with its values sorted, whatever their case.
    [Fact]
    public async Task SetAggregationProperties_AValueFilter_CarriesTheRowsFields_WithItsValuesSorted()
    {
        //Arrange
        var row = CreateRow("Color");
        row.MeasureId = "mass";
        row.UnitOfMeasureId = "kg";
        row.IndexFieldName = "Color-x";
        row.Size = 7;
        row.TermValuesSortingType = "NameAscending";
        row.Values = ["red", "Blue", "green"];

        //Act
        await CreateController().SetAggregationProperties(StoreId, [row, CreateRow("Size")]);

        //Assert
        var filter = Assert.IsType<AttributeFilter>(_saved[0]);
        Assert.Equal(("Color", "mass", "kg", "Color-x", (int?)7, "NameAscending", 0), (filter.Key, filter.MeasureId, filter.UnitOfMeasureId, filter.IndexFieldName, filter.FacetSize, filter.TermValuesSortingType, filter.Order));
        Assert.Equal(["Blue", "green", "red"], filter.Values.Select(x => x.Id));
        Assert.Null(((AttributeFilter)_saved[1]).Values);
    }

    // A property in several languages, without a dictionary, gets a filter per language of the store, named by the
    // language in lower case, right after its own, with the same settings; a dictionary property and a property in one
    // language get none, and a row matches its property by the exact name.
    [Fact]
    public async Task SetAggregationProperties_AMultilanguagePropertyWithoutDictionary_GetsAFilterPerStoreLanguage()
    {
        //Arrange
        _properties.AddRange([
            new Property { Name = "Description", Multilanguage = true },
            new Property { Name = "Brand", Multilanguage = true, Dictionary = true },
            new Property { Name = "Size" },
            new Property { Name = "Notes", Multilanguage = true },
        ]);
        var row = CreateRow("Description");
        row.Size = 5;
        row.Values = ["x"];

        //Act
        await CreateController().SetAggregationProperties(StoreId, [row, CreateRow("Brand"), CreateRow("Size"), CreateRow("notes")]);

        //Assert
        Assert.Equal([("Description", 0), ("Description_en-us", 1), ("Description_de-de", 2), ("Brand", 3), ("Size", 4), ("notes", 5)], _saved.Select(x => (x.Key, x.Order)));
        Assert.All(_saved.Take(3).Cast<AttributeFilter>(), x => Assert.Equal(((int?)5, "x"), (x.FacetSize, x.Values.Single().Id)));
    }

    // The filters per language follow their row: a row not selected gets none.
    [Fact]
    public async Task SetAggregationProperties_AMultilanguagePropertyNotSelected_GetsNoFilterPerLanguage()
    {
        //Arrange
        _properties.Add(new Property { Name = "Description", Multilanguage = true });
        var row = CreateRow("Description");
        row.IsSelected = false;

        //Act
        await CreateController().SetAggregationProperties(StoreId, [row, CreateRow("Size")]);

        //Assert
        Assert.Equal(["Size"], _saved.Select(x => x.Key));
    }

    // A range filter's bounds, in any order and repeated, become ranges: under the first, between each two, over the last.
    [Fact]
    public async Task SetAggregationProperties_ARangeFilter_TurnsItsBoundsIntoRanges()
    {
        //Arrange
        var row = CreateRow("Weight", RangeType);
        row.MeasureId = "mass";
        row.UnitOfMeasureId = "kg";
        row.IndexFieldName = "Weight";
        row.Values = ["10", "2.5", "20", "10"];

        //Act
        await CreateController().SetAggregationProperties(StoreId, [row]);

        //Assert
        var filter = Assert.IsType<RangeFilter>(Assert.Single(_saved));
        Assert.Equal(("Weight", "mass", "kg", "Weight", 0), (filter.Key, filter.MeasureId, filter.UnitOfMeasureId, filter.IndexFieldName, filter.Order));
        Assert.Equal(
            [("under-2.5", null, "2.5", true), ("2.5-10", "2.5", "10", true), ("10-20", "10", "20", true), ("over-20", "20", null, true)],
            filter.Values.Select(x => (x.Id, x.Lower, x.Upper, x.IncludeLower)));
        Assert.All(filter.Values, x => Assert.False(x.IncludeUpper));
    }

    // A range filter from 0 keeps the range under 0, as a property's values may be negative.
    [Fact]
    public async Task SetAggregationProperties_ARangeFilterFromZero_KeepsTheRangeUnderZero()
    {
        //Arrange
        var row = CreateRow("Temperature", RangeType);
        row.Values = ["0", "10"];

        //Act
        await CreateController().SetAggregationProperties(StoreId, [row]);

        //Assert
        Assert.Equal(["under-0", "0-10", "over-10"], ((RangeFilter)Assert.Single(_saved)).Values.Select(x => x.Id));
    }

    [Fact]
    public async Task SetAggregationProperties_ARangeFilterWithoutBounds_HasNoRanges()
    {
        //Arrange
        var row = CreateRow("Weight", RangeType);
        row.Values = [];

        //Act
        await CreateController().SetAggregationProperties(StoreId, [row]);

        //Assert
        Assert.Null(((RangeFilter)Assert.Single(_saved)).Values);
    }

    // A price range from 0 has no range of negative prices: its first range is above 0, 0 left out.
    [Fact]
    public async Task SetAggregationProperties_APriceRangeFromZero_HasNoRangeOfNegativePrices()
    {
        //Arrange
        var row = CreatePriceRow("USD");
        row.Values = ["100", "0", "500"];

        //Act
        await CreateController().SetAggregationProperties(StoreId, [row]);

        //Assert
        var filter = Assert.IsType<PriceRangeFilter>(Assert.Single(_saved));
        Assert.Equal(("USD", 0), (filter.Currency, filter.Order));
        Assert.Equal(
            [("under-100", "0", "100", false), ("100-500", "100", "500", true), ("over-500", "500", null, true)],
            filter.Values.Select(x => (x.Id, x.Lower, x.Upper, x.IncludeLower)));
    }

    [Fact]
    public async Task SetAggregationProperties_APriceRangeAboveZero_StartsUnderItsFirstBound()
    {
        //Arrange
        var row = CreatePriceRow("EUR");
        row.Values = ["50", "100"];

        //Act
        await CreateController().SetAggregationProperties(StoreId, [row]);

        //Assert
        Assert.Equal(
            [("under-50", null, "50", true), ("50-100", "50", "100", true), ("over-100", "100", null, true)],
            ((PriceRangeFilter)Assert.Single(_saved)).Values.Select(x => (x.Id, x.Lower, x.Upper, x.IncludeLower)));
    }

    // A row of a type the back office does not know becomes no filter, but still takes its place in the order.
    [Fact]
    public async Task SetAggregationProperties_ARowOfAnUnknownType_BecomesNoFilter_ButTakesItsPlaceInTheOrder()
    {
        //Act
        await CreateController().SetAggregationProperties(StoreId, [CreateRow("Color"), CreateRow("Size", "Other"), CreateRow("Material")]);

        //Assert
        Assert.Equal([("Color", 0), ("Material", 2)], _saved.Select(x => (x.Key, x.Order)));
    }

    [Fact]
    public async Task GetAggregationProperties_AStoreThatDoesNotExist_ReturnsNoContent()
    {
        //Arrange
        _store = null;

        //Act
        var result = await CreateController().GetAggregationProperties(StoreId);

        //Assert
        Assert.IsType<NoContentResult>(result.Result);
    }

    // The store's filters first, selected, in their order; then every property of the store's catalog, a price range per
    // currency of the store and the index's own keys, each name once, whatever its case.
    [Fact]
    public async Task GetAggregationProperties_ListsTheFiltersFirst_ThenThePropertiesCurrenciesAndKeys_EachNameOnce()
    {
        //Arrange
        _storeFilters = [new AttributeFilter { Key = "Size", FacetSize = 10 }, new PriceRangeFilter { Currency = "USD", Order = 1 }];
        _properties.AddRange([new Property { Name = "Color" }, new Property { Name = "size" }, new Property { Name = "Weight", MeasureId = "mass" }]);

        //Act
        var rows = GetRows(await CreateController().GetAggregationProperties(StoreId));

        //Assert
        Assert.Equal(
            [
                ("Size", AttributeType, true, 10), ("Price USD", PriceRangeType, true, null), ("Color", AttributeType, false, null),
                ("Weight", AttributeType, false, null), ("Price EUR", PriceRangeType, false, null), ("__outline", AttributeType, false, 0),
                ("__outline_named", AttributeType, false, 0), ("__path", AttributeType, false, 0),
            ],
            rows.Select(x => (x.Name, x.Type, x.IsSelected, x.Size)));
        Assert.Equal("mass", rows.Single(x => x.Name == "Weight").MeasureId);
        Assert.Equal("EUR", rows.Single(x => x.Name == "Price EUR").Currency);
    }

    // Each filter as its row: a value filter's values sorted, whatever their case, and none as an empty list; a range's
    // and a price range's bounds sorted as numbers, each once.
    [Fact]
    public async Task GetAggregationProperties_ShowsEachFilterAsItsRow()
    {
        //Arrange
        _storeFilters =
        [
            new AttributeFilter
            {
                Key = "Color", MeasureId = "m", UnitOfMeasureId = "u", IndexFieldName = "Color-x", FacetSize = 7, TermValuesSortingType = "NameAscending",
                Values = [new AttributeFilterValue { Id = "red" }, new AttributeFilterValue { Id = "Blue" }],
            },
            new AttributeFilter { Key = "Size", Order = 1 },
            new RangeFilter
            {
                Key = "Weight", MeasureId = "mass", UnitOfMeasureId = "kg", IndexFieldName = "Weight", Order = 2,
                Values = [new RangeFilterValue { Lower = "10", Upper = "20" }, new RangeFilterValue { Upper = "2.5" }, new RangeFilterValue { Lower = "2.5", Upper = "10" }, new RangeFilterValue { Lower = "20" }],
            },
            new RangeFilter { Key = "Height", Order = 3 },
            new PriceRangeFilter { Currency = "EUR", Order = 4, Values = [new RangeFilterValue { Lower = "0", Upper = "100" }, new RangeFilterValue { Lower = "100" }] },
        ];

        //Act
        var rows = GetRows(await CreateController().GetAggregationProperties(StoreId));

        //Assert
        var color = rows[0];
        Assert.Equal(("Color", AttributeType, "m", "u", "Color-x", (int?)7, "NameAscending"), (color.Name, color.Type, color.MeasureId, color.UnitOfMeasureId, color.IndexFieldName, color.Size, color.TermValuesSortingType));
        Assert.Equal(["Blue", "red"], color.Values);
        Assert.Empty(rows[1].Values);
        var weight = rows[2];
        Assert.Equal(("Weight", RangeType, "mass", "kg", "Weight"), (weight.Name, weight.Type, weight.MeasureId, weight.UnitOfMeasureId, weight.IndexFieldName));
        Assert.Equal(["2.5", "10", "20"], weight.Values);
        Assert.Null(rows[3].Values);
        var price = rows[4];
        Assert.Equal(("Price EUR", PriceRangeType, "EUR"), (price.Name, price.Type, price.Currency));
        Assert.Equal(["0", "100"], price.Values);
        Assert.All(rows.Take(5), x => Assert.True(x.IsSelected));
    }

    [Fact]
    public async Task GetAggregationProperties_AStoreWithoutFilters_SelectsNone()
    {
        //Arrange
        _properties.Add(new Property { Name = "Color" });

        //Act
        var rows = GetRows(await CreateController().GetAggregationProperties(StoreId));

        //Assert
        Assert.Equal(6, rows.Count);
        Assert.All(rows, x => Assert.False(x.IsSelected));
    }

    private CatalogBrowseFiltersController CreateController()
    {
        var storeService = new Mock<IStoreService>();
        storeService
            .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync((IList<string> ids, string _, bool _) => _store != null && ids.Contains(_store.Id) ? [_store] : []);
        var propertyService = new Mock<IPropertyService>();
        propertyService
            .Setup(x => x.GetAllCatalogPropertiesAsync(CatalogId))
            .ReturnsAsync(() => _properties.ToList());
        var settingsManager = new Mock<ISettingsManager>();
        settingsManager
            .Setup(x => x.GetObjectSettingAsync(ModuleConstants.Settings.Search.DefaultAggregationSize.Name, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new ObjectSettingEntry { Value = 25 });

        return new CatalogBrowseFiltersController(storeService.Object, propertyService.Object, _browseFilterService.Object,
            Mock.Of<IPropertyDictionaryItemSearchService>(), settingsManager.Object);
    }

    private static AggregationProperty CreateRow(string name, string type = AttributeType)
    {
        return new AggregationProperty { Name = name, Type = type, IsSelected = true };
    }

    private static AggregationProperty CreatePriceRow(string currency)
    {
        return new AggregationProperty { Name = $"Price {currency}", Type = PriceRangeType, Currency = currency, IsSelected = true };
    }

    private static IList<AggregationProperty> GetRows(ActionResult<AggregationProperty[]> result)
    {
        return Assert.IsType<AggregationProperty[]>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }
}
