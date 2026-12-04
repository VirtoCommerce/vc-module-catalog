using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Moq;
using VirtoCommerce.CatalogModule.Core.MCP.StoreSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Data.MCP.StoreSetup;
using VirtoCommerce.CatalogModule.Data.Search.BrowseFilters;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Testing;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.StoreModule.Core.Model;
using Xunit;

namespace VirtoCommerce.CatalogModule.Tests.MCP.StoreSetup;

// The storefront's filters, Catalog's filters part of a store's setup: the store's filters are kept by the module's browse
// filter service in the store's settings, so these tests read and save them as the back office does. Where the catalog
// section takes part, Store's order is kept (TestStoreSetup): the catalog part plans and applies before this one.
public partial class CatalogStoreSetupPartTests
{
    private const string NoMore = "Each property and each currency has one filter.";
    private const string FiltersRead = "catalog:BrowseFilters:Read";
    private const string FiltersUpdate = "catalog:BrowseFilters:Update";

    // The section's filters as the agent reads them.
    [Fact]
    public async Task GetStateAsync_ShowsTheFilters_InTheirOrder_WithoutTheFiltersPerLanguage()
    {
        //Arrange
        AddProperties();
        await SaveFiltersAsync(CreateStore(),
            new AttributeFilter { Key = "Description", FacetSize = 25 },
            new AttributeFilter { Key = "Description_de-de", FacetSize = 25, Order = 1 },
            // A language the store no longer has.
            new AttributeFilter { Key = "Description_fr-fr", FacetSize = 25, Order = 2 },
            new AttributeFilter { Key = "Brand", FacetSize = 10, Order = 3, Values = [new AttributeFilterValue { Id = "zeta" }, new AttributeFilterValue { Id = "Alpha" }] },
            new RangeFilter { Key = "Length", Order = 4, Values = [new RangeFilterValue { Upper = "10" }, new RangeFilterValue { Lower = "10", Upper = "20.50" }, new RangeFilterValue { Lower = "20.50" }] },
            new PriceRangeFilter { Currency = "USD", Order = 5, Values = [new RangeFilterValue { Lower = "0", Upper = "100", IncludeLower = false }, new RangeFilterValue { Lower = "100" }] });

        //Act
        var state = (CatalogStoreSetupFiltersSection)await CreateFiltersPart().GetStateAsync(CreateStore());

        //Assert
        Assert.Equal("""
            [{"type":"value","property":"Description","size":25},{"type":"value","property":"Brand","values":["Alpha","zeta"],"size":10},{"type":"range","property":"Length","bounds":[10,20.5]},{"type":"price_range","bounds":[0,100],"currency":"USD"}]
            """, ToJson(state.Filters));
    }

    // A filter named after another one is a filter of its own unless it is that property's filter per language: when it
    // is a property itself, when the other property is in one language or has a dictionary, or without the underscore.
    [Fact]
    public async Task GetStateAsync_ShowsAFilterNamedAfterAnotherOne_WhenItIsNoFilterPerLanguage()
    {
        //Arrange
        _properties[CatalogId] =
        [
            new Property { Name = "Description", Multilanguage = true },
            new Property { Name = "Description_note" },
            new Property { Name = "Material", Multilanguage = true, Dictionary = true },
            new Property { Name = "Color" },
        ];
        string[] keys = ["Description", "Description_note", "Descriptions", "Material", "Material_de-de", "Color", "Color_de-de"];
        await SaveFiltersAsync(CreateStore(), keys.Select((x, i) => (IBrowseFilter)new AttributeFilter { Key = x, Order = i }).ToArray());

        //Act
        var state = (CatalogStoreSetupFiltersSection)await CreateFiltersPart().GetStateAsync(CreateStore());

        //Assert
        Assert.Equal(keys, state.Filters.Select(x => x.Property));
    }

    // A filter the converter makes no row of, such as one of a kind a solution adds, is left out, as the back office's API
    // leaves it out: the state shows the other filters, and a plan compares the other filters.
    [Fact]
    public async Task AFilterTheConverterMakesNoRowOf_IsLeftOut()
    {
        //Arrange
        AddProperties();
        var browseFilterService = new Mock<IBrowseFilterService>();
        browseFilterService
            .Setup(x => x.GetStoreAggregationsAsync(It.IsAny<string>()))
            .ReturnsAsync(new List<IBrowseFilter> { new AttributeFilter { Key = "Brand", FacetSize = 25 }, new OwnKindFilter { Key = "Rating", Order = 1 } });
        var part = CreateFiltersPart(browseFilterService.Object);

        //Act
        var state = (CatalogStoreSetupFiltersSection)await part.GetStateAsync(CreateStore());
        var plan = (CatalogStoreSetupFiltersPlan)await part.PlanAsync(CreateContext(CreateStore()), new CatalogStoreSetupFiltersSection
        {
            Filters = [new CatalogStoreSetupFilter { Property = "Brand" }, new CatalogStoreSetupFilter { Property = "Color" }],
        });

        //Assert
        Assert.Equal(["Brand"], state.Filters.Select(x => x.Property));
        Assert.Empty(plan.Errors);
        Assert.Equal("""[{"type":"value","property":"Brand","size":25}]""", ToJson(Assert.Single(plan.Changes).From));
    }

    // A store whose filters were never saved shows none, and that state sent back changes nothing; a filters section needs
    // both permissions all the same, as Store refuses a section the user may not change.
    [Fact]
    public async Task GetStateAsync_AStoreWithoutFilters_HasNone()
    {
        //Arrange
        _stores.Add(CreateStore());

        //Act
        var state = (CatalogStoreSetupFiltersSection)await CreateFiltersPart().GetStateAsync(CreateStore());
        var repeat = await CreateFiltersPart().PlanAsync(CreateContext(CreateStore()), state);

        //Assert
        Assert.Null(state.Filters);
        Assert.Equal("{}", ToJson(state));
        Assert.Empty(repeat.Changes);
        Assert.Equal([FiltersRead, FiltersUpdate], repeat.RequiredPermissions);
    }

    // A store saved without a catalog shows its filters as they are.
    [Fact]
    public async Task GetStateAsync_AStoreWithoutACatalog_ShowsItsFilters()
    {
        //Arrange
        var store = CreateStore();
        store.Catalog = null;
        await SaveFiltersAsync(store, new AttributeFilter { Key = "Color", FacetSize = 25 });

        //Act
        var state = (CatalogStoreSetupFiltersSection)await CreateFiltersPart().GetStateAsync(store);

        //Assert
        Assert.Equal("Color", Assert.Single(state.Filters).Property);
    }

    // The section's list is the store's complete list, in its order: the row shows the filters before and after, each
    // property and currency spelled as the catalog and the store spell them, the values sorted. Nothing is saved yet.
    [Fact]
    public async Task PlanAsync_Filters_AreTheCompleteList_InOrder_ShownBeforeAndAfter()
    {
        //Arrange
        AddProperties();
        await SaveFiltersAsync(CreateStore(), new AttributeFilter { Key = "Brand", FacetSize = 25 });
        var store = CreateStore();
        store.Currencies = ["USD"];

        //Act
        var plan = await PlanFiltersAsync(store,
            new CatalogStoreSetupFilter { Property = "color", Values = [" red ", "Blue"] },
            new CatalogStoreSetupFilter { Property = "brand" },
            new CatalogStoreSetupFilter { Type = "range", Property = "length", Bounds = [10, 20.50m] },
            new CatalogStoreSetupFilter { Type = "price_range", Currency = " usd ", Bounds = [0, 100] });

        //Assert
        Assert.Empty(plan.Errors);
        Assert.Empty(plan.Warnings);
        var change = Assert.Single(plan.Changes);
        Assert.Equal("filters", change.Field);
        Assert.Equal("""[{"type":"value","property":"Brand","size":25}]""", ToJson(change.From));
        Assert.Equal("""
            [{"type":"value","property":"Color","values":["Blue","red"],"size":25},{"type":"value","property":"Brand","size":25},{"type":"range","property":"Length","bounds":[10,20.5]},{"type":"price_range","bounds":[0,100],"currency":"USD"}]
            """, ToJson(change.To));
        Assert.Equal([("Color", 0), ("Brand", 1), ("Length", 2), ("price", 3)], plan.Filters.Select(x => (x.Key, x.Order)));
        // It shows the store's filters and changes them.
        Assert.Equal([FiltersRead, FiltersUpdate], plan.RequiredPermissions);
        Assert.Empty(_saves);
        Assert.Equal(["Brand"], (await GetFiltersAsync()).Select(x => x.Key));
    }

    // Applying saves the filters into the store's settings through the store service, after the catalog part's changes,
    // as Store applies the parts; the filters per language follow the store's languages. The state sent back plans nothing,
    // and still needs both permissions, as any filters section does.
    [Fact]
    public async Task ApplyAsync_SavesTheFilters_AfterTheCatalog_AndTheStateSentBackPlansNothing()
    {
        //Arrange
        _saved[CatalogId] = new Catalog { Id = CatalogId, Name = "EU catalog", Languages = [new CatalogLanguage { LanguageCode = "de-DE", IsDefault = true }] };
        AddProperties();
        var store = CreateStore();
        store.Languages = ["de-DE", "en-US"];
        _stores.Add(store.CloneTyped());
        var sections = CreateSections(new CatalogStoreSetupSection(), new CatalogStoreSetupFilter { Property = "Description" }, new CatalogStoreSetupFilter { Property = "Brand", Size = 10 });

        //Act
        await CreateStoreSetup().RunAsync(StoreSetupManager(), store, sections, dryRun: false);
        var state = (CatalogStoreSetupFiltersSection)await CreateFiltersPart().GetStateAsync(_stores[0]);
        var repeat = await CreateFiltersPart().PlanAsync(CreateContext(_stores[0].CloneTyped()), state);

        //Assert
        Assert.Equal(["catalog eu-catalog", "store eu-store"], _saves);
        Assert.Equal([("Description", 0), ("Description_de-de", 1), ("Description_en-us", 2), ("Brand", 3)], (await GetFiltersAsync()).Select(x => (x.Key, x.Order)));
        Assert.Empty(repeat.Changes);
        Assert.Equal([FiltersRead, FiltersUpdate], repeat.RequiredPermissions);
    }

    // A new store's filters are saved after its new catalog, into the store basics saved before.
    [Fact]
    public async Task ApplyAsync_ANewStoreWithANewCatalog_SavesTheCatalog_ThenTheFilters()
    {
        //Arrange
        var store = CreateNewStore();
        store.Currencies = ["EUR"];
        // Basics saves a new store's row before Catalog's parts apply.
        _stores.Add(store.CloneTyped());
        var sections = CreateSections(new CatalogStoreSetupSection { Name = "EU catalog" },
            new CatalogStoreSetupFilter { Property = "__OUTLINE_named" }, new CatalogStoreSetupFilter { Type = "price_range", Currency = "EUR", Bounds = [50] });

        //Act
        var context = await CreateStoreSetup().RunAsync(StoreSetupManager(), store, sections, isNewStore: true, dryRun: false);

        //Assert
        Assert.Equal(["catalog:create", "catalog:read"], context.Plans[CatalogStoreSetupPart.PartName].RequiredPermissions);
        Assert.Equal([FiltersRead, FiltersUpdate], context.Plans[CatalogStoreSetupFiltersPart.PartName].RequiredPermissions);
        Assert.Equal([$"catalog {context.Store.Catalog}", "store new-store"], _saves);
        var filters = await GetFiltersAsync("new-store");
        var outline = Assert.IsType<AttributeFilter>(filters[0]);
        Assert.Equal(("__outline_named", 0, (int?)0), (outline.Key, outline.Order, outline.FacetSize));
        var price = Assert.IsType<PriceRangeFilter>(filters[1]);
        Assert.Equal(("EUR", 1), (price.Currency, price.Order));
        Assert.Equal(["under-50", "over-50"], price.Values.Select(x => x.Id));
    }

    // A store whose catalog is missing takes filters that need no property, and applying saves them.
    [Fact]
    public async Task ApplyAsync_AStoreWhoseCatalogIsMissing_SavesFiltersThatNeedNoProperty()
    {
        //Arrange
        var store = CreateStore();
        store.Currencies = ["USD"];
        _stores.Add(store.CloneTyped());
        var context = CreateContext(store);
        var plan = await CreateFiltersPart().PlanAsync(context, new CatalogStoreSetupFiltersSection
        {
            Filters = [new CatalogStoreSetupFilter { Type = "price_range", Currency = "USD", Bounds = [10] }],
        });

        //Act
        await CreateFiltersPart().ApplyAsync(context, plan);

        //Assert
        Assert.Empty(plan.Errors);
        Assert.Equal(["store eu-store"], _saves);
        Assert.IsType<PriceRangeFilter>(Assert.Single(await GetFiltersAsync()));
    }

    // [] removes every filter: the row shows them going, and the store keeps an empty list.
    [Fact]
    public async Task PlanAsync_AnEmptyList_RemovesEveryFilter()
    {
        //Arrange
        await SaveFiltersAsync(CreateStore(), new AttributeFilter { Key = "Brand", FacetSize = 25 });
        var context = CreateContext(CreateStore());

        //Act
        var plan = (CatalogStoreSetupFiltersPlan)await CreateFiltersPart().PlanAsync(context, new CatalogStoreSetupFiltersSection { Filters = [] });
        await CreateFiltersPart().ApplyAsync(context, plan);

        //Assert
        var change = Assert.Single(plan.Changes);
        Assert.Equal(("""[{"type":"value","property":"Brand","size":25}]""", "[]"), (ToJson(change.From), ToJson(change.To)));
        Assert.Empty(plan.Filters);
        Assert.Empty(await GetFiltersAsync());
    }

    [Fact]
    public async Task PlanAsync_AnEmptyList_ForAStoreWithoutFilters_ChangesNothing()
    {
        //Arrange
        _stores.Add(CreateStore());

        //Act
        var plan = await PlanFiltersAsync(CreateStore());

        //Assert
        Assert.Empty(plan.Changes);
        Assert.Null(plan.Filters);
        Assert.Equal([FiltersRead, FiltersUpdate], plan.RequiredPermissions);
    }

    // A value filter's size: left out, the default size, or every value of an index field; sent, as sent. Values left
    // out or empty: every value. An index field is spelled as the index spells it, and a property as the catalog does.
    [Fact]
    public async Task PlanAsync_AValueFilter_GetsItsSize_AndAnIndexFieldShowsEveryValue()
    {
        //Arrange
        AddProperties();

        //Act
        var plan = await PlanFiltersAsync(CreateStore(),
            new CatalogStoreSetupFilter { Property = "__PATH" },
            new CatalogStoreSetupFilter { Property = "__outline", Size = 5 },
            new CatalogStoreSetupFilter { Property = "Color", Values = [] },
            new CatalogStoreSetupFilter { Property = "Brand", Size = 0 },
            new CatalogStoreSetupFilter { Type = "VALUE", Property = "size" },
            new CatalogStoreSetupFilter { Type = " value ", Property = "Weight" });

        //Assert
        Assert.Empty(plan.Errors);
        Assert.Equal("""
            [{"type":"value","property":"__path","size":0},{"type":"value","property":"__outline","size":5},{"type":"value","property":"Color","size":25},{"type":"value","property":"Brand","size":0},{"type":"value","property":"Size","size":25},{"type":"value","property":"Weight","size":25}]
            """, ToJson(Assert.Single(plan.Changes).To));
        Assert.Null(((AttributeFilter)plan.Filters[2]).Values);
        // A measure property's filter counts in the measure's default unit, as the back office sets it.
        var weight = (AttributeFilter)plan.Filters[5];
        Assert.Equal(("mass", "kg", "Weight"), (weight.MeasureId, weight.UnitOfMeasureId, weight.IndexFieldName));
        Assert.Empty(plan.Warnings);
    }

    // The back office's settings a filter does not carry stay with the filter of the same property and kind.
    [Fact]
    public async Task PlanAsync_AValueFilter_KeepsTheBackOfficesSettings()
    {
        //Arrange
        AddProperties();
        await SaveFiltersAsync(CreateStore(), new AttributeFilter
        {
            Key = "BRAND", FacetSize = 25, TermValuesSortingType = "NameAscending", IndexFieldName = "brand_x", Values = [new AttributeFilterValue { Id = "x" }],
        });

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Property = "Brand", Values = ["y"] });

        //Assert
        var brand = (AttributeFilter)Assert.Single(plan.Filters);
        Assert.Equal(("Brand", "NameAscending", "brand_x", (int?)25), (brand.Key, brand.TermValuesSortingType, brand.IndexFieldName, brand.FacetSize));
        Assert.Equal(["y"], brand.Values.Select(x => x.Id));
    }

    [Fact]
    public async Task PlanAsync_AFilterOfAnotherKind_StartsAfresh()
    {
        //Arrange
        AddProperties();
        await SaveFiltersAsync(CreateStore(), new AttributeFilter { Key = "Length", FacetSize = 25, TermValuesSortingType = "NameAscending", IndexFieldName = "len" });

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Type = "range", Property = "Length", Bounds = [5] });

        //Assert
        var length = Assert.IsType<RangeFilter>(Assert.Single(plan.Filters));
        Assert.Null(length.IndexFieldName);
        Assert.Equal(["under-5", "over-5"], length.Values.Select(x => x.Id));
    }

    // A property in several languages also gets a filter per language of the store, which the row leaves out.
    [Fact]
    public async Task PlanAsync_APropertyInSeveralLanguages_GetsAFilterPerLanguageOfTheStore()
    {
        //Arrange
        AddProperties();
        var store = CreateStore();
        store.Languages = ["de-DE", "en-US"];

        //Act
        var plan = await PlanFiltersAsync(store, new CatalogStoreSetupFilter { Property = "description" });

        //Assert
        Assert.Equal(["Description", "Description_de-de", "Description_en-us"], plan.Filters.Select(x => x.Key));
        Assert.Equal("""[{"type":"value","property":"Description","size":25}]""", ToJson(Assert.Single(plan.Changes).To));
    }

    // A range on a number, an integer or a measure property; a measure's range counts in its default unit, which a warning
    // names. Bounds are saved without trailing zeros, and below 0 too.
    [Fact]
    public async Task PlanAsync_ARange_OnANumberIntegerOrMeasureProperty()
    {
        //Arrange
        AddProperties();

        //Act
        var plan = await PlanFiltersAsync(CreateStore(),
            new CatalogStoreSetupFilter { Type = "Range", Property = "Weight", Bounds = [0.5m, 2.0m, 10] },
            new CatalogStoreSetupFilter { Type = "range", Property = "Pieces", Bounds = [-5, 0, 5] },
            new CatalogStoreSetupFilter { Type = "range", Property = "Depth", Bounds = [1] },
            new CatalogStoreSetupFilter { Type = "range", Property = "Height", Bounds = [1] });

        //Assert
        Assert.Empty(plan.Errors);
        Assert.Equal("""
            [{"type":"range","property":"Weight","bounds":[0.5,2,10]},{"type":"range","property":"Pieces","bounds":[-5,0,5]},{"type":"range","property":"Depth","bounds":[1]},{"type":"range","property":"Height","bounds":[1]}]
            """, ToJson(Assert.Single(plan.Changes).To));
        var weight = (RangeFilter)plan.Filters[0];
        Assert.Equal(("mass", "kg", "Weight"), (weight.MeasureId, weight.UnitOfMeasureId, weight.IndexFieldName));
        Assert.Equal([(null, "0.5"), ("0.5", "2"), ("2", "10"), ("10", null)], weight.Values.Select(x => (x.Lower, x.Upper)));
        Assert.Equal([(null, "-5"), ("-5", "0"), ("0", "5"), ("5", null)], ((RangeFilter)plan.Filters[1]).Values.Select(x => (x.Lower, x.Upper)));
        // A measure property without its measure, and a number property, count in no unit.
        Assert.All(plan.Filters.Skip(2).Cast<RangeFilter>(), x => Assert.Equal(((string)null, (string)null, (string)null), (x.MeasureId, x.UnitOfMeasureId, x.IndexFieldName)));
        Assert.Equal(["The bounds of 'Weight' are in Kilogram (kg)."], plan.Warnings);
    }

    // A bound below 0.0001, which a bound without trailing zeros writes with an exponent (5E-05), is read back: the state
    // shows it, and a plan compares it.
    [Fact]
    public async Task ARangeBoundBelowATenThousandth_IsShownAndPlanned()
    {
        //Arrange
        AddProperties();
        await SaveFiltersAsync(CreateStore(), new RangeFilter { Key = "Length", Values = [new RangeFilterValue { Upper = "0.00005" }, new RangeFilterValue { Lower = "0.00005" }] });

        //Act
        var state = (CatalogStoreSetupFiltersSection)await CreateFiltersPart().GetStateAsync(CreateStore());
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Type = "range", Property = "Length", Bounds = [0.00005m, 1] });

        //Assert
        Assert.Equal([0.00005m], Assert.Single(state.Filters).Bounds);
        Assert.Empty(plan.Errors);
        Assert.Equal("""[{"type":"range","property":"Length","bounds":[0.00005,1]}]""", ToJson(Assert.Single(plan.Changes).To));
    }

    // A unit the back office set for the filter stays, and the warning names it; a unit the measure no longer has is
    // named by no warning.
    [Theory]
    [InlineData("g", "Weight-g", "The bounds of 'Weight' are in Gram (g).")]
    [InlineData("lb", "Weight-lb", null)]
    public async Task PlanAsync_ARangeOnAMeasure_KeepsTheUnitTheBackOfficeSet(string unit, string indexFieldName, string warning)
    {
        //Arrange
        AddProperties();
        await SaveFiltersAsync(CreateStore(), new RangeFilter
        {
            Key = "Weight", MeasureId = "mass", UnitOfMeasureId = unit, IndexFieldName = indexFieldName, Values = [new RangeFilterValue { Upper = "100" }, new RangeFilterValue { Lower = "100" }],
        });

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Type = "range", Property = "Weight", Bounds = [500] });

        //Assert
        var weight = (RangeFilter)Assert.Single(plan.Filters);
        Assert.Equal((unit, indexFieldName), (weight.UnitOfMeasureId, weight.IndexFieldName));
        Assert.Equal(warning == null ? [] : [warning], plan.Warnings);
    }

    [Fact]
    public async Task PlanAsync_ARangeOnAText_IsRefused()
    {
        //Arrange
        AddProperties();

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Type = "range", Property = "Color", Bounds = [1] });

        //Assert
        Assert.Equal(["filters[0]: a range needs a number, integer or measure property, and 'Color' holds ShortText. A value filter lists its values."], plan.Errors);
    }

    // Bounds: at least one, ascending, each once; the refusal lists them sorted.
    [Theory]
    [InlineData(null, "filters[0]: a range needs bounds, at least one.")]
    [InlineData("", "filters[0]: a range needs bounds, at least one.")]
    [InlineData("10,5", "filters[0]: bounds ascend, each once: 5, 10.")]
    [InlineData("5,5.0", "filters[0]: bounds ascend, each once: 5.")]
    public async Task PlanAsync_ARangeWithoutAscendingBounds_IsRefused(string bounds, string error)
    {
        //Arrange
        AddProperties();

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Type = "range", Property = "Length", Bounds = ParseBounds(bounds) });

        //Assert
        Assert.Equal([error], plan.Errors);
    }

    [Theory]
    [InlineData("values")]
    [InlineData("size")]
    [InlineData("currency")]
    public async Task PlanAsync_ARangeWithAValueFiltersField_IsRefused(string field)
    {
        //Arrange
        AddProperties();
        var filter = new CatalogStoreSetupFilter { Type = "range", Property = "Length", Bounds = [1] };
        SetField(filter, field);

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), filter);

        //Assert
        Assert.Equal(["filters[0]: a range filter takes property and bounds; values and size are for value filters, currency for price_range."], plan.Errors);
    }

    // A price range's currency is one of the store's: the refusal lists them.
    [Theory]
    [InlineData("GBP", "USD,EUR", "filters[0]: a price range needs a currency of the store: USD, EUR.")]
    [InlineData(null, "USD", "filters[0]: a price range needs a currency of the store: USD.")]
    [InlineData("USD", "", "filters[0]: a price range needs a currency of the store: the store has none.")]
    public async Task PlanAsync_APriceRangeInACurrencyTheStoreHasNot_IsRefused(string currency, string currencies, string error)
    {
        //Arrange
        var store = CreateStore();
        store.Currencies = currencies.Split(',', System.StringSplitOptions.RemoveEmptyEntries);

        //Act
        var plan = await PlanFiltersAsync(store, new CatalogStoreSetupFilter { Type = "price_range", Currency = currency, Bounds = [10] });

        //Assert
        Assert.Equal([error], plan.Errors);
    }

    [Fact]
    public async Task PlanAsync_APriceRangeBelowZero_IsRefused()
    {
        //Arrange
        var store = CreateStore();
        store.Currencies = ["USD"];

        //Act
        var plan = await PlanFiltersAsync(store, new CatalogStoreSetupFilter { Type = "price_range", Currency = "USD", Bounds = [-1, 10] });

        //Assert
        Assert.Equal(["filters[0]: a price bound is 0 or more."], plan.Errors);
    }

    [Theory]
    [InlineData("property")]
    [InlineData("values")]
    [InlineData("size")]
    public async Task PlanAsync_APriceRangeWithAPropertyFiltersField_IsRefused(string field)
    {
        //Arrange
        var store = CreateStore();
        store.Currencies = ["USD"];
        var filter = new CatalogStoreSetupFilter { Type = "price_range", Currency = "USD", Bounds = [10] };
        SetField(filter, field);

        //Act
        var plan = await PlanFiltersAsync(store, filter);

        //Assert
        Assert.Equal(["filters[0]: a price range takes currency and bounds; property is for value and range filters, values and size for value filters."], plan.Errors);
    }

    [Theory]
    [InlineData("bounds", "filters[0]: a value filter takes property, values and size; bounds are for range and price_range, currency for price_range.")]
    [InlineData("currency", "filters[0]: a value filter takes property, values and size; bounds are for range and price_range, currency for price_range.")]
    [InlineData("negative size", "filters[0]: size is 0 or more.")]
    [InlineData("empty value", "filters[0]: values holds an empty value.")]
    [InlineData("no property", "filters[0]: a value or range filter needs property.")]
    public async Task PlanAsync_AValueFilterWithAnotherFiltersField_OrAWrongValue_IsRefused(string field, string error)
    {
        //Arrange
        AddProperties();
        var filter = new CatalogStoreSetupFilter { Property = "Color" };
        SetField(filter, field);

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), filter);

        //Assert
        Assert.Equal([error], plan.Errors);
    }

    // A property the catalog does not have: the refusal names the product and variation properties, each once.
    [Fact]
    public async Task PlanAsync_APropertyTheCatalogHasNot_IsRefused_WithTheCatalogsProperties()
    {
        //Arrange
        AddProperties();
        _properties[CatalogId].AddRange([new Property { Name = "brand" }, new Property { Name = "material" }]);

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Property = "Colour" });

        //Assert
        Assert.Equal(["filters[0]: 'Colour' is not a product or variation property of the store's catalog. Its properties: Brand, Color, Depth, Description, Height, Length, material, Pieces, Size, Weight."], plan.Errors);
    }

    [Theory]
    [InlineData(50, "")]
    [InlineData(51, " and 1 more")]
    public async Task PlanAsync_APropertyTheCatalogHasNot_NamesAtMost50OfItsProperties(int count, string more)
    {
        //Arrange
        _properties[CatalogId] = Enumerable.Range(1, count).Select(x => new Property { Name = $"P{x:00}" }).ToList();

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Property = "Colour" });

        //Assert
        var expected = string.Join(", ", Enumerable.Range(1, 50).Select(x => $"P{x:00}"));
        Assert.Equal([$"filters[0]: 'Colour' is not a product or variation property of the store's catalog. Its properties: {expected}{more}."], plan.Errors);
    }

    // A new catalog has no properties yet, even one created again under the id of a catalog that had some: the catalog
    // section of the same call creates it before the filters are checked.
    [Fact]
    public async Task PlanAsync_ACatalogCreatedAgain_HasNoPropertyForAFilter()
    {
        //Arrange
        AddProperties();
        var sections = CreateSections(new CatalogStoreSetupSection { Name = "EU catalog" }, new CatalogStoreSetupFilter { Property = "Brand" });

        //Act
        var context = await CreateStoreSetup().RunAsync(StoreSetupManager(), CreateStore(), sections);

        //Assert
        Assert.True(((CatalogStoreSetupPlan)context.Plans[CatalogStoreSetupPart.PartName]).IsNewCatalog);
        Assert.Equal(["filters[0]: 'Brand' is not a product or variation property of the store's catalog. It has none."],
            context.Plans[CatalogStoreSetupFiltersPart.PartName].Errors);
    }

    // A property's type says what it applies to, not where it is declared: product and variation properties declared on
    // a category are filters, as most properties are.
    [Fact]
    public async Task PlanAsync_PropertiesDeclaredOnACategory_AreFilters()
    {
        //Arrange
        AddProperties();

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Property = "Color" }, new CatalogStoreSetupFilter { Property = "Size" });

        //Assert
        Assert.Empty(plan.Errors);
        Assert.Equal(["Color", "Size"], plan.Filters.Select(x => x.Key));
    }

    // A property that applies to categories or to the catalog has its values there, and products inherit none of them,
    // so the product index has nothing to show: the refusal says so, in the back office's terms.
    [Theory]
    [InlineData("season", "'Season' applies to categories (property type Category): its values are set on categories, ")]
    [InlineData("region", "'Region' applies to catalogs (property type Catalog): its values are set on the catalog, ")]
    public async Task PlanAsync_APropertyThatAppliesToCategoriesOrTheCatalog_IsRefused(string property, string start)
    {
        //Arrange
        AddProperties();

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Property = property });

        //Assert
        Assert.Equal([$"filters[0]: {start}and products don't inherit them, so the filter would show nothing. Name a property that applies to products or variations; one declared on a category counts."], plan.Errors);
    }

    [Fact]
    public async Task PlanAsync_AFilterOfAnUnknownType_OrNone_IsRefused()
    {
        //Arrange
        AddProperties();

        //Act
        var plan = await PlanFiltersAsync(CreateStore(), new CatalogStoreSetupFilter { Type = "slider", Property = "Length" }, null);

        //Assert
        Assert.Equal(["filters[0]: type 'slider' is not value, range or price_range.", "filters[1]: a filter is an object, such as { \"property\": \"Brand\" }."], plan.Errors);
    }

    // Each property and each currency has one filter: the refusal names the first.
    [Fact]
    public async Task PlanAsync_TheSameFilterTwice_IsRefused()
    {
        //Arrange
        AddProperties();
        var store = CreateStore();
        store.Currencies = ["USD"];

        //Act
        var plan = await PlanFiltersAsync(store,
            new CatalogStoreSetupFilter { Property = "Length" },
            new CatalogStoreSetupFilter { Type = "range", Property = "LENGTH", Bounds = [1] },
            new CatalogStoreSetupFilter { Type = "price_range", Currency = "USD", Bounds = [10] },
            new CatalogStoreSetupFilter { Type = "price_range", Currency = "usd", Bounds = [20] });

        //Assert
        Assert.Equal([$"filters[1]: 'Length' is filters[0] already. {NoMore}", $"filters[3]: 'Price USD' is filters[2] already. {NoMore}"], plan.Errors);
    }

    // Every refusal is listed, and a refused list plans nothing to change.
    [Fact]
    public async Task PlanAsync_RefusedFilters_AreAllListed_AndPlanNothing()
    {
        //Arrange
        AddProperties();
        await SaveFiltersAsync(CreateStore(), new AttributeFilter { Key = "Brand", FacetSize = 25 });

        //Act
        var plan = await PlanFiltersAsync(CreateStore(),
            new CatalogStoreSetupFilter { Property = "Colour" },
            new CatalogStoreSetupFilter { Property = "Color" },
            new CatalogStoreSetupFilter { Type = "slider" });

        //Assert
        Assert.Equal(2, plan.Errors.Count);
        Assert.StartsWith("filters[0]: 'Colour' is not", plan.Errors[0]);
        Assert.StartsWith("filters[2]: type 'slider'", plan.Errors[1]);
        Assert.Null(plan.Filters);
        Assert.Empty(plan.Changes);
        Assert.Equal([FiltersRead, FiltersUpdate], plan.RequiredPermissions);
    }

    // A catalog section the catalog part refuses leaves the filters unchecked: its errors refuse the call, and the filters
    // would be checked against a catalog the call does not leave.
    [Fact]
    public async Task PlanAsync_ACatalogRefused_LeavesTheFiltersUnchecked()
    {
        //Arrange
        AddEuCatalog();
        var sections = CreateSections(new CatalogStoreSetupSection { Id = "missing" }, new CatalogStoreSetupFilter { Property = "Colour" });

        //Act
        var context = await CreateStoreSetup().RunAsync(StoreSetupManager(), CreateStore(), sections);

        //Assert
        var catalogPlan = context.Plans[CatalogStoreSetupPart.PartName];
        Assert.Equal(["Catalog 'missing' does not exist. get_store_setup_options lists the catalogs."], catalogPlan.Errors);
        Assert.Equal(["catalog:read"], catalogPlan.RequiredPermissions);
        var filtersPlan = context.Plans[CatalogStoreSetupFiltersPart.PartName];
        Assert.Empty(filtersPlan.Errors);
        Assert.Empty(filtersPlan.Changes);
        Assert.Equal([FiltersRead, FiltersUpdate], filtersPlan.RequiredPermissions);
    }

    // Store plans the catalog part before the filters part, so the filters of a call that switches the store's catalog are
    // checked against the catalog the store switches to.
    [Theory]
    [InlineData("Fabric", null)]
    [InlineData("Brand", "filters[0]: 'Brand' is not a product or variation property of the store's catalog. Its properties: Fabric.")]
    public async Task PlanAsync_ASwitch_ChecksTheFiltersAgainstTheNewCatalog(string property, string error)
    {
        //Arrange
        AddMainCatalog();
        var sections = CreateSections(new CatalogStoreSetupSection { Id = MainId }, new CatalogStoreSetupFilter { Property = property });

        //Act
        var context = await CreateStoreSetup().RunAsync(StoreSetupManager(), CreateStore(), sections);

        //Assert
        Assert.Empty(context.Plans[CatalogStoreSetupPart.PartName].Errors);
        Assert.Equal(error == null ? [] : [error], context.Plans[CatalogStoreSetupFiltersPart.PartName].Errors);
    }

    // One call switches the store to another catalog and sets filters of that catalog's properties: the switch is saved
    // first, and the filters after it, into the store with its new catalog.
    [Fact]
    public async Task ApplyStoreSetup_SwitchesTheCatalog_AndSetsFiltersOfTheNewCatalog_InOneCall()
    {
        //Arrange
        AddMainCatalog();
        _stores.Add(CreateStore());
        // The sections in either order: Store plans and applies the parts by name.
        var sections = new Dictionary<string, object>
        {
            [CatalogStoreSetupFiltersPart.PartName] = new CatalogStoreSetupFiltersSection { Filters = [new CatalogStoreSetupFilter { Property = "fabric" }] },
            [CatalogStoreSetupPart.PartName] = new CatalogStoreSetupSection { Id = MainId },
        };

        //Act
        var context = await CreateStoreSetup().RunAsync(StoreSetupManager(), CreateStore(), sections, dryRun: false);

        //Assert
        Assert.All(context.Plans.Values, x => Assert.Empty(x.Errors));
        Assert.Equal(["store eu-store", "store eu-store"], _saves);
        Assert.Equal(MainId, _stores[0].Catalog);
        Assert.Equal(["Fabric"], (await GetFiltersAsync()).Select(x => x.Key));
    }

    // get_store shows a part's state with the part's read permission: the filters with catalog:BrowseFilters:Read, which the
    // back office's filters API asks for; catalog:read shows the catalog without them.
    [Fact]
    public async Task GetStore_ShowsTheFilters_OnlyWithBrowseFiltersRead()
    {
        //Arrange
        AddEuCatalog();
        AddProperties();
        await SaveFiltersAsync(CreateStore(), new AttributeFilter { Key = "Brand", FacetSize = 25 });
        var catalogReader = McpTestUser.WithPermissions("catalog-reader", "catalog:read");
        var filtersReader = McpTestUser.WithPermissions("filters-reader", "catalog:read", FiltersRead);

        //Act
        var withoutFilters = await CreateStoreSetup().GetStatesAsync(catalogReader, CreateStore());
        var withFilters = await CreateStoreSetup().GetStatesAsync(filtersReader, CreateStore());

        //Assert
        Assert.Equal("""{"id":"eu-catalog","name":"EU catalog"}""", ToJson(withoutFilters[CatalogStoreSetupPart.PartName]));
        Assert.Equal($"Not shown: needs {FiltersRead}.", withoutFilters[CatalogStoreSetupFiltersPart.PartName]);
        Assert.Equal("""{"filters":[{"type":"value","property":"Brand","size":25}]}""", ToJson(withFilters[CatalogStoreSetupFiltersPart.PartName]));
    }

    // apply_store_setup with the filters needs catalog:BrowseFilters:Update, which the back office's API needs to save
    // them, and catalog:BrowseFilters:Read, as the preview shows the store's filters: Store refuses the section to a user
    // without either before anything is shown, as it refuses any section the user may not change.
    [Theory]
    [InlineData(FiltersRead, FiltersUpdate)]
    [InlineData(FiltersUpdate, FiltersRead)]
    public async Task ApplyStoreSetup_TheFilters_NeedBothFiltersPermissions(string granted, string missing)
    {
        //Arrange
        AddProperties();
        _stores.Add(CreateStore());
        var sections = new Dictionary<string, object>
        {
            [CatalogStoreSetupFiltersPart.PartName] = new CatalogStoreSetupFiltersSection { Filters = [new CatalogStoreSetupFilter { Property = "Brand" }] },
        };
        var user = McpTestUser.Create("filters-user").WithPermissions("catalog:read", granted);

        //Act
        var refused = await Assert.ThrowsAsync<McpForbiddenException>(() => CreateStoreSetup().RunAsync(user.ToPrincipal(), CreateStore(), sections, dryRun: false));
        var allowed = await CreateStoreSetup().RunAsync(user.WithPermissions(missing).ToPrincipal(), CreateStore(), sections);

        //Assert
        Assert.Equal($"Your {missing} permission does not cover store 'eu-store'.", refused.Message);
        Assert.Null(await GetFiltersAsync());
        Assert.Single(allowed.Plans[CatalogStoreSetupFiltersPart.PartName].Changes);
    }

    // The permissions of the back office's filters screen, which Catalog registers no scope for: granted globally.
    [Fact]
    public void FiltersPart_Permissions_AreTheBackOfficesFiltersPermissions_GrantedGlobally()
    {
        //Act
        var permissions = CreateFiltersPart().Permissions;

        //Assert
        Assert.Equal((FiltersRead, FiltersUpdate, FiltersUpdate, (string)null), (permissions.Read, permissions.Update, permissions.Create, permissions.ScopeType));
    }

    // get_store_setup_options shows the section's schema: the filters, each with its fields as the agent spells them.
    [Fact]
    public void Section_Schema_ShowsTheFilters_WithTheirFields()
    {
        //Act
        var schema = AIJsonUtilities.CreateJsonSchema(typeof(CatalogStoreSetupFiltersSection), serializerOptions: McpSerialization.Options);

        //Assert
        var filter = schema.GetProperty("properties").GetProperty("filters").GetProperty("items").GetProperty("properties");
        Assert.Equal(["type", "property", "values", "size", "bounds", "currency"], filter.EnumerateObject().Select(x => x.Name));
        Assert.StartsWith("value (the default)", filter.GetProperty("type").GetProperty("description").GetString());
    }

    // The catalog Main, which a store switches to, with its one property.
    private void AddMainCatalog()
    {
        AddEuCatalog();
        AddProperties();
        _saved[MainId] = new Catalog { Id = MainId, Name = "Main", Languages = [new CatalogLanguage { LanguageCode = "de-DE", IsDefault = true }] };
        _properties[MainId] = [new Property { Name = "Fabric" }];
    }

    // The EU catalog in the store's languages and more.
    private void AddEuCatalog()
    {
        _saved[CatalogId] = new Catalog
        {
            Id = CatalogId,
            Name = "EU catalog",
            Languages = [new CatalogLanguage { LanguageCode = "de-DE", IsDefault = true }, new CatalogLanguage { LanguageCode = "en-US" }],
        };
    }

    // The EU catalog's properties: texts, a description in several languages, a dictionary, numbers, a measure with its
    // units and one without its measure, a number that names a measure, a variation's, and properties that apply to
    // categories and to the catalog. Some are declared on a category, as most properties are.
    private void AddProperties()
    {
        _properties[CatalogId] =
        [
            new Property { Name = "Brand", Dictionary = true },
            new Property { Name = "Color", CategoryId = "shirts" },
            new Property { Name = "Description", Multilanguage = true },
            new Property { Name = "Length", ValueType = PropertyValueType.Number },
            new Property { Name = "Pieces", ValueType = PropertyValueType.Integer },
            new Property { Name = "Weight", ValueType = PropertyValueType.Measure, MeasureId = "mass" },
            new Property { Name = "Depth", ValueType = PropertyValueType.Measure },
            new Property { Name = "Height", ValueType = PropertyValueType.Number, MeasureId = "mass" },
            new Property { Name = "Season", Type = PropertyType.Category, CategoryId = "shirts" },
            new Property { Name = "Region", Type = PropertyType.Catalog },
            new Property { Name = "Size", Type = PropertyType.Variation, CategoryId = "shirts" },
        ];
        _measures["mass"] = new Measure
        {
            Id = "mass",
            Units = [new MeasureUnit { Id = "g", Code = "g", Name = "Gram" }, new MeasureUnit { Id = "kg", Code = "kg", Name = "Kilogram", IsDefault = true }],
        };
    }

    private async Task<CatalogStoreSetupFiltersPlan> PlanFiltersAsync(Store store, params CatalogStoreSetupFilter[] filters)
    {
        return (CatalogStoreSetupFiltersPlan)await CreateFiltersPart().PlanAsync(CreateContext(store), new CatalogStoreSetupFiltersSection { Filters = filters });
    }

    // A call's catalog section and filters section.
    private static Dictionary<string, object> CreateSections(CatalogStoreSetupSection catalog, params CatalogStoreSetupFilter[] filters)
    {
        return new Dictionary<string, object>
        {
            [CatalogStoreSetupPart.PartName] = catalog,
            [CatalogStoreSetupFiltersPart.PartName] = new CatalogStoreSetupFiltersSection { Filters = filters },
        };
    }

    // A user who may read and change the catalog part and the filters part.
    private static ClaimsPrincipal StoreSetupManager()
    {
        return McpTestUser.WithPermissions("store-setup-manager", "catalog:read", "catalog:update", "catalog:create", FiltersRead, FiltersUpdate);
    }

    // The store's filters as the back office saves them, for the store the store service then returns.
    private async Task SaveFiltersAsync(Store store, params IBrowseFilter[] filters)
    {
        _stores.Add(store);
        await new BrowseFilterService(_storeService.Object).SaveStoreAggregationsAsync(store.Id, filters);
        _saves.Clear();
    }

    private async Task<IList<IBrowseFilter>> GetFiltersAsync(string storeId = "eu-store")
    {
        return await new BrowseFilterService(_storeService.Object).GetStoreAggregationsAsync(storeId);
    }

    private static void SetField(CatalogStoreSetupFilter filter, string field)
    {
        switch (field)
        {
            case "property": filter.Property = "Color"; break;
            case "no property": filter.Property = null; break;
            case "values": filter.Values = ["red"]; break;
            case "empty value": filter.Values = ["red", " "]; break;
            case "size": filter.Size = 5; break;
            case "negative size": filter.Size = -1; break;
            case "bounds": filter.Bounds = [1]; break;
            case "currency": filter.Currency = "USD"; break;
        }
    }

    private static List<decimal> ParseBounds(string bounds)
    {
        return bounds?.Split(',', System.StringSplitOptions.RemoveEmptyEntries).Select(x => decimal.Parse(x, CultureInfo.InvariantCulture)).ToList();
    }

    private static string ToJson(object value)
    {
        return JsonSerializer.Serialize(value, McpSerialization.Options);
    }

    // A filter of a kind a solution adds, which the converter makes no row of.
    private sealed class OwnKindFilter : IBrowseFilter
    {
        public string Key { get; init; }

        public int Order { get; init; }

        public IList<IBrowseFilterValue> GetValues()
        {
            return [];
        }
    }
}
