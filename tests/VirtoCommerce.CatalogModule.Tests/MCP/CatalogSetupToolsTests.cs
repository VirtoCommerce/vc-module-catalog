using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.MCP.Tools;
using VirtoCommerce.MCP.Testing;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// setup_catalog and apply_catalog_changes over the test data: the physical catalog X (Printers > Laser, with the products
// X-100 in Laser and X-200 in Printers), Y marked LEAK-Y, and the virtual catalog V, which links Printers and Y's Tools.
// Saves change the test data and are logged in Writes.
[Trait("Category", "Unit")]
public class CatalogSetupToolsTests
{
    public const string IndexSentence = "The storefront shows it after the search index updates, usually within a minute.";

    // Dictionary values of the tests: one value of "finish", and the values of "color", of which "broken" fails to save.
    private static readonly string[] _satin = ["Satin"];
    private static readonly string[] _colorValues = ["red", "broken"];

    // A new category's code and SEO record are slugs, which need the code pages the platform registers at startup.
    static CatalogSetupToolsTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // Printers exists in X, named here in other letter case; Inkjet and Scanners are new.
    private static readonly object[] _printerTree =
    [
        new
        {
            name = "PRINTERS",
            children = new object[]
            {
                new
                {
                    name = "Inkjet",
                    properties = new object[]
                    {
                        new { name = "pages_per_minute", display_name = "Pages per minute", type = "integer", required = true },
                        new { name = "color_mode", display_name = "Color mode", values = new[] { "Color", "Mono" } },
                    },
                },
            },
        },
        new { name = "Scanners" },
    ];

    [Fact]
    public async Task ACatalogBuilder_SeesTheSetupTools()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var visible = harness.GetVisibleToolNames(BuilderOf(CatalogX));

        // Assert
        Assert.Contains("setup_catalog", visible);
        Assert.Contains("apply_catalog_changes", visible);
    }

    // A preview row names up to 30 values of a dictionary property, else 20 and how many others, a count of thousands with
    // its separator.
    [Theory]
    [InlineData(30, "short_text, product, values: v01, v02, v03, v04, v05, v06, v07, v08, v09, v10, v11, v12, v13, v14, v15, v16, v17, v18, " +
        "v19, v20, v21, v22, v23, v24, v25, v26, v27, v28, v29, v30")]
    [InlineData(31, "short_text, product, values: v01, v02, v03, v04, v05, v06, v07, v08, v09, v10, v11, v12, v13, v14, v15, v16, v17, v18, " +
        "v19, v20 and 11 more")]
    [InlineData(1021, "short_text, product, values: v01, v02, v03, v04, v05, v06, v07, v08, v09, v10, v11, v12, v13, v14, v15, v16, v17, v18, " +
        "v19, v20 and 1,001 more")]
    public async Task SetupCatalog_APropertyOfManyValues_ListsUpTo30(int count, string expected)
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] categories = [new { name = "Shelves", properties = new object[] { new { name = "shade", values = Enumerable.Range(1, count).Select(x => $"v{x:00}").ToArray() } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, categories);

        // Assert
        Assert.Equal(expected, GetTo(result.EnsureSucceeded().Json, "property 'shade' of category 'Shelves'"));
    }

    [Fact]
    public async Task SetupCatalog_ACatalogOneStoreSellsFrom_CountsTheStoreInTheSingular()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Stores.RemoveAll(x => x.Id == StoreV);
        await using var harness = CreateHarness(data);

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, _printerTree);

        // Assert
        Assert.Contains("The change reaches the 1 store that sells from this catalog.", GetWarnings(result.EnsureSucceeded().Json));
    }

    [Fact]
    public async Task SetupCatalog_DryRun_PreviewsWhatIsNewAndSavesNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, _printerTree);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.True(json.GetProperty("dry_run").GetBoolean());
        Assert.Equal(["category 'Scanners'", "category 'Printers > Inkjet'", "property 'pages_per_minute' of category 'Printers > Inkjet'",
            "property 'color_mode' of category 'Printers > Inkjet'"], GetFields(json));
        Assert.Equal("integer, product, required", GetTo(json, "property 'pages_per_minute' of category 'Printers > Inkjet'"));
        Assert.Equal("short_text, product, values: Color, Mono", GetTo(json, "property 'color_mode' of category 'Printers > Inkjet'"));
        Assert.Equal("Adds 2 categories and 2 properties. Already there, left as they are: 1 category.", json.GetProperty("summary").GetString());
        Assert.Contains("The change reaches the 2 stores that sell from this catalog.", GetWarnings(json));
        Assert.Equal("Store V, Store X", json.GetProperty("sold_by").GetString());
        Assert.Equal(IndexSentence, json.GetProperty("storefront").GetString());
        Assert.Empty(data.Writes);
        Assert.Equal(4, data.Categories.Count);
        Assert.Empty(data.Properties);
    }

    // Categories level by level, a new category as REST's single save gives it; then the properties and their values.
    [Fact]
    public async Task SetupCatalog_Applied_SavesAsTheBackOfficeWould()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, _printerTree, dryRun: false);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.False(json.GetProperty("dry_run").GetBoolean());
        Assert.Equal("2 stores", json.GetProperty("sold_by").GetString());
        Assert.Equal(["save categories Scanners, Inkjet", "save properties pages_per_minute, color_mode", "save values Color, Mono"], data.Writes);

        var inkjet = data.Categories.Single(x => x.Name == "Inkjet");
        Assert.Equal((CatalogX, PrintersX, "inkjet", true), (inkjet.CatalogId, inkjet.ParentId, inkjet.Code, inkjet.IsActive));
        Assert.Equal("inkjet", Assert.Single(inkjet.SeoInfos).SemanticUrl);
        Assert.Null(data.Categories.Single(x => x.Name == "Scanners").ParentId);

        var pages = data.Properties.Single(x => x.Name == "pages_per_minute");
        Assert.Equal((inkjet.Id, PropertyValueType.Integer, PropertyType.Product, true), (pages.CategoryId, pages.ValueType, pages.Type, pages.Required));
        Assert.Equal("Pages per minute", Assert.Single(pages.DisplayNames).Name);

        var colorMode = data.Properties.Single(x => x.Name == "color_mode");
        Assert.True(colorMode.Dictionary);
        Assert.Equal(["Color", "Mono"], data.DictionaryItems.Where(x => x.PropertyId == colorMode.Id).OrderBy(x => x.SortOrder).Select(x => x.Alias));
    }

    [Fact]
    public async Task SetupCatalog_WithoutDryRun_WaitsForApprovalAndSavesNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await CallAsync(harness, CatalogBuilder(), "setup_catalog", new { catalog_id = CatalogX, categories = _printerTree, dryRun = false });

        // Assert
        result.EnsureOutcome(McpToolCallOutcome.PendingApproval);
        Assert.Empty(data.Writes);
    }

    [Fact]
    public async Task SetupCatalog_TheSameCallAgain_ChangesNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        (await SetupAsync(harness, CatalogBuilder(), CatalogX, _printerTree, dryRun: false)).EnsureSucceeded();
        var writes = data.Writes.Count;

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, _printerTree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.StartsWith("Nothing to change: catalog 'Office X' already has these categories and properties.", result.Error);
        Assert.Equal(writes, data.Writes.Count);
    }

    // A new category under a new one is saved after it, with its id.
    [Fact]
    public async Task SetupCatalog_ANewCategoryUnderANewOne_IsSavedAfterIt()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        object[] tree = [new { name = "Scanners", children = new object[] { new { name = "Flatbed" } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, tree, dryRun: false);

        // Assert
        result.EnsureSucceeded();
        Assert.Equal(["save categories Scanners", "save categories Flatbed"], data.Writes);
        Assert.Equal(data.Categories.Single(x => x.Name == "Scanners").Id, data.Categories.Single(x => x.Name == "Flatbed").ParentId);
    }

    // Y's Tools linked into X's root shows in X's tree, but belongs to Y.
    [Fact]
    public async Task SetupCatalog_ACategoryLinkedFromAnotherCatalog_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = ToolsY, ListEntryType = nameof(Category), CatalogId = CatalogX });
        await using var harness = CreateHarness(data);
        object[] tree = [new { name = "LEAK-Y Tools", children = new object[] { new { name = "Drills" } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, tree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("'LEAK-Y Tools' is linked into the catalog from another catalog: set up its categories in that catalog.", result.Error);
    }

    [Fact]
    public async Task SetupCatalog_APropertySentTwiceForOneCategory_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] tree = [new { name = "Scanners", properties = new object[] { new { name = "dpi", type = "integer" }, new { name = "DPI", type = "integer" } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, tree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("'DPI' is sent twice for category 'Scanners'.", result.Error);
    }

    // As CategoryValidator refuses it on save.
    [Fact]
    public async Task SetupCatalog_ACategoryNameLongerThanTheSaveTakes_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, [new { name = new string('n', 129) }]);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("must be 128 characters or fewer", result.Error);
    }

    [Fact]
    public async Task SetupCatalog_AnExistingPropertyOfAnotherDefinition_IsLeftAsItIsWithAWarning()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-color", "color", PrintersX, PropertyValueType.ShortText));
        await using var harness = CreateHarness(data);
        object[] tree = [new { name = "Printers", properties = new object[] { new { name = "color", type = "integer", required = true } }, children = new object[] { new { name = "Inkjet" } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, tree);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal(["category 'Printers > Inkjet'"], GetFields(json));
        Assert.Contains("Property 'color' of category 'Printers' exists with type short_text and required false; setup_catalog leaves it as it is. " +
            "apply_catalog_changes change_property changes its display name, required and values.", GetWarnings(json));
    }

    [Fact]
    public async Task SetupCatalog_APropertyTheCategoryInherits_IsNotAddedAgain()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-brand", "brand", PrintersX, PropertyValueType.ShortText));
        await using var harness = CreateHarness(data);
        object[] tree = [new { name = "Printers", children = new object[] { new { name = "Laser", properties = new object[] { new { name = "brand" } } }, new { name = "Inkjet" } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, tree);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal(["category 'Printers > Inkjet'"], GetFields(json));
        Assert.Equal("Adds 1 category. Already there, left as they are: 2 categories and 1 property.", json.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task SetupCatalog_AVirtualCatalog_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogV, _printerTree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("Catalog 'Virtual V' is a virtual catalog", result.Error);
    }

    [Fact]
    public async Task SetupCatalog_AFieldANodeDoesNotTake_IsRefusedWithItsPath()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        object[] tree = [new { name = "Printers", children = new object[] { new { name = "Inkjet", propertys = Array.Empty<object>() } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, tree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("categories[0].children[0]", result.Error);
        Assert.Contains("not a field it takes", result.Error);
        Assert.Empty(data.Writes);
    }

    // As PropertyValidator refuses it on save.
    [Fact]
    public async Task SetupCatalog_APropertyNameWithSpaces_IsRefusedAsTheSaveRefusesIt()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] tree = [new { name = "Scanners", properties = new object[] { new { name = "Pages per minute" } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, tree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("can contain only Latin letters, digits, underscore", result.Error);
    }

    // The back office's name check refuses a name another catalog has with another type; the refusal names no catalog.
    [Fact]
    public async Task SetupCatalog_ANameOfAnotherTypeInAnotherCatalog_IsRefusedWithoutNamingIt()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("LEAK-Y-voltage", "voltage", ToolsY, PropertyValueType.Integer, CatalogY));
        await using var harness = CreateHarness(data);
        object[] tree = [new { name = "Scanners", properties = new object[] { new { name = "voltage", type = "short_text" } } }];

        // Act
        var result = await SetupAsync(harness, BuilderOf(CatalogX), CatalogX, tree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("A property named 'voltage' exists with another type, here or in another catalog", result.Error);
        AssertNoLeak(result);
    }

    [Fact]
    public async Task SetupCatalog_BuilderOfX_GetsTheAnswerOfAnUnknownCatalogForY()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var ofY = await SetupAsync(harness, BuilderOf(CatalogX), CatalogY, _printerTree);
        var unknown = await SetupAsync(harness, BuilderOf(CatalogX), "nope-catalog", _printerTree);

        // Assert
        Assert.False(ofY.Succeeded);
        Assert.Equal(unknown.Error, ofY.Error.Replace(CatalogY, "nope-catalog"));
    }

    [Fact]
    public async Task SetupCatalog_BuilderOfX_SetsUpX()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await SetupAsync(harness, BuilderOf(CatalogX), CatalogX, _printerTree);

        // Assert
        result.EnsureSucceeded();
        AssertNoLeak(result);
    }

    [Fact]
    public async Task SetupCatalog_WithoutTheMetadataPermission_IsRefusedForItsProperties()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var user = McpTestUser.Create("no-metadata").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, .. BuildPermissions,
            "catalog:dictionary-property:edit"]);

        // Act
        var result = await SetupAsync(harness, user, CatalogX, _printerTree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("needs catalog:metadata-property:edit, granted for every catalog", result.Error);
    }

    [Fact]
    public async Task SetupCatalog_DictionaryValuesWithoutTheirPermission_AreRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var user = McpTestUser.Create("no-dictionary").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, .. BuildPermissions,
            "catalog:metadata-property:edit"]);

        // Act
        var result = await SetupAsync(harness, user, CatalogX, _printerTree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("Dictionary values need catalog:dictionary-property:edit", result.Error);
    }

    // A reader of X who may create categories in Y only sees the tool, and is refused the categories of X.
    [Fact]
    public async Task SetupCatalog_AUserWhoMayCreateCategoriesElsewhere_IsRefusedTheCategoriesOfX()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var user = McpTestUser.Create("reader-of-x").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, .. GlobalPropertyPermissions])
            .WithScopedPermission("catalog:categories:create", CatalogScope, CatalogY);

        // Act
        var result = await SetupAsync(harness, user, CatalogX, [new { name = "Scanners" }]);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("Your catalog:categories:create permission does not cover catalog 'Office X'.", result.Error);
        Assert.Empty(data.Writes);
    }

    // Longer than the database keeps: the plan refuses it, as the save would fail.
    [Fact]
    public async Task SetupCatalog_AValueLongerThanTheDatabaseKeeps_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] tree = [new { name = "Scanners", properties = new object[] { new { name = "finish", values = new[] { new string('x', 513) } } } }];

        // Act
        var result = await SetupAsync(harness, CatalogBuilder(), CatalogX, tree);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("A value of 'finish' has 513 characters; the catalog keeps at most 512.", result.Error);
    }

    // The limits of a call are consts; the descriptions name them, so the agent sends a bigger tree or list in parts.
    [Fact]
    public async Task TheDescriptions_NameTheLimitsOfACall()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var setup = harness.GetTool("setup_catalog").ProtocolTool.Description;
        var apply = harness.GetTool("apply_catalog_changes").ProtocolTool.Description;

        // Assert
        Assert.Contains($"At most {CatalogSetupTools.MaxCategories} categories and {CatalogSetupTools.MaxProperties} properties a call.", setup);
        Assert.Contains($"At most {CatalogSetupTools.MaxChanges} changes a call.", apply);
    }

    // As many categories as a call takes are planned; one more is refused.
    [Fact]
    public async Task SetupCatalog_OneCategoryMoreThanACallTakes_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var categories = Enumerable.Range(1, CatalogSetupTools.MaxCategories + 1).Select(x => (object)new { name = $"Category {x}" }).ToArray();

        // Act
        var atTheLimit = await SetupAsync(harness, CatalogBuilder(), CatalogX, categories[..CatalogSetupTools.MaxCategories]);
        var aboveIt = await SetupAsync(harness, CatalogBuilder(), CatalogX, categories);

        // Assert
        Assert.StartsWith($"Adds {CatalogSetupTools.MaxCategories} categories.", atTheLimit.EnsureSucceeded().Json.GetProperty("summary").GetString());
        Assert.False(aboveIt.Succeeded);
        Assert.Contains($"The tree has {CatalogSetupTools.MaxCategories + 1} categories and 0 properties; a call takes at most " +
            $"{CatalogSetupTools.MaxCategories} categories and {CatalogSetupTools.MaxProperties} properties.", aboveIt.Error);
    }

    // As many properties as a call takes are planned, here on one category; one more is refused.
    [Fact]
    public async Task SetupCatalog_OnePropertyMoreThanACallTakes_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var properties = Enumerable.Range(1, CatalogSetupTools.MaxProperties + 1).Select(x => (object)new { name = $"property_{x}" }).ToArray();

        // Act
        var atTheLimit = await SetupAsync(harness, CatalogBuilder(), CatalogX, [new { name = "Scanners", properties = properties[..CatalogSetupTools.MaxProperties] }]);
        var aboveIt = await SetupAsync(harness, CatalogBuilder(), CatalogX, [new { name = "Scanners", properties }]);

        // Assert
        Assert.Equal($"Adds 1 category and {CatalogSetupTools.MaxProperties} properties.", atTheLimit.EnsureSucceeded().Json.GetProperty("summary").GetString());
        Assert.False(aboveIt.Succeeded);
        Assert.Contains($"The tree has 1 category and {CatalogSetupTools.MaxProperties + 1} properties; a call takes at most " +
            $"{CatalogSetupTools.MaxCategories} categories and {CatalogSetupTools.MaxProperties} properties.", aboveIt.Error);
    }

    // As many changes as a call takes are planned; one more is refused.
    [Fact]
    public async Task ApplyCatalogChanges_OneChangeMoreThanACallTakes_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var changes = Enumerable.Range(1, CatalogSetupTools.MaxChanges + 1).Select(x => (object)new { add_category = new { name = $"Category {x}" } }).ToArray();

        // Act
        var atTheLimit = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes[..CatalogSetupTools.MaxChanges]);
        var aboveIt = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);

        // Assert
        Assert.StartsWith($"Adds {CatalogSetupTools.MaxChanges} categories.", atTheLimit.EnsureSucceeded().Json.GetProperty("summary").GetString());
        Assert.False(aboveIt.Succeeded);
        Assert.Contains($"{CatalogSetupTools.MaxChanges + 1} changes were sent; a call takes at most {CatalogSetupTools.MaxChanges}.", aboveIt.Error);
    }

    // Each change sees the ones before it: a category added, then its property; a rename, then the move by the new path.
    [Fact]
    public async Task ApplyCatalogChanges_EachChangeSeesTheOnesBeforeIt()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        object[] changes =
        [
            new { add_category = new { parent = "Printers", name = "Inkjet" } },
            new { add_property = new { category = "Printers > Inkjet", property = new { name = "tank_count", type = "integer" } } },
            new { rename_category = new { category = "Printers > Laser", name = "Laser printers" } },
            new { move_category = new { category = "Printers > Laser printers" } },
            new { rename_category = new { category = "Laser printers", name = "Lasers" } },
        ];

        // Act
        var dryRun = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);
        var applied = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes, dryRun: false);

        // Assert
        var json = dryRun.EnsureSucceeded().Json;
        Assert.Equal(["category 'Printers > Inkjet'", "property 'tank_count' of category 'Printers > Inkjet'", "category 'Printers > Laser': name",
            "category 'Printers > Laser printers': parent", "category 'Laser printers': name"], GetFields(json));
        Assert.Equal("the catalog's root", GetTo(json, "category 'Printers > Laser printers': parent"));
        Assert.Equal("Adds 1 category and 1 property; renames 2 categories; moves 1 category.", json.GetProperty("summary").GetString());

        applied.EnsureSucceeded();
        Assert.Equal(["save categories Inkjet", "save properties tank_count", "save categories Laser printers", "save categories Laser printers",
            "save categories Lasers"], data.Writes);
        var laser = data.GetCategory(LaserX);
        Assert.Equal(("Lasers", null), (laser.Name, laser.ParentId));
        var inkjet = data.Categories.Single(x => x.Name == "Inkjet");
        Assert.Equal(inkjet.Id, data.Properties.Single(x => x.Name == "tank_count").CategoryId);
    }

    [Fact]
    public async Task ApplyCatalogChanges_DryRun_LeavesTheDataAsItWas()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-finish", "finish", PrintersX, PropertyValueType.ShortText, dictionary: true));
        data.DictionaryItems.Add(new PropertyDictionaryItem { Id = "d-matte", PropertyId = "p-finish", Alias = "Matte" });
        await using var harness = CreateHarness(data);
        object[] changes =
        [
            new { rename_category = new { category = "Printers > Laser", name = "Laser printers" } },
            new { move_category = new { category = "Printers > Laser printers" } },
            new { change_property = new { category = "Printers", property = "finish", display_name = "Finish", required = true, add_values = new[] { "Satin" } } },
            new { add_category = new { name = "Scanners" } },
        ];

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);

        // Assert
        result.EnsureSucceeded();
        Assert.Empty(data.Writes);
        Assert.Equal(("Laser", PrintersX), (data.GetCategory(LaserX).Name, data.GetCategory(LaserX).ParentId));
        var finish = data.Properties.Single();
        Assert.Equal((false, 0), (finish.Required, finish.DisplayNames?.Count ?? 0));
        Assert.Single(data.DictionaryItems);
        Assert.Equal(4, data.Categories.Count);
    }

    [Fact]
    public async Task ApplyCatalogChanges_AddingACategoryNamedLikeASibling_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { add_category = new { parent = "Printers", name = "LASER" } } });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("category 'Printers' already has a category named 'LASER'.", result.Error);
    }

    // Two categories have a property of that name: the request says whose.
    [Fact]
    public async Task ApplyCatalogChanges_APropertyNameTwoCategoriesHave_IsRefusedNamingThem()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Categories.Add(new Category { Id = "x-scanners", Code = "scanners", Name = "Scanners", CatalogId = CatalogX, IsActive = true });
        data.Properties.Add(CreateProperty("p-color", "color", PrintersX, PropertyValueType.ShortText));
        data.Properties.Add(CreateProperty("p-scanner-color", "color", "x-scanners", PropertyValueType.ShortText));
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_property = new { property = "color" } } });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("'color' is a property of 2 categories: 'Printers', 'Scanners'. Give category to say whose.", result.Error);
    }

    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategory_CountsWhatIsLostAndCannotBeUndone()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(new CatalogProduct { Id = "x-p1-red", Code = "X-100-RED", Name = "Laser printer, red", CatalogId = CatalogX, CategoryId = PrintersX, MainProductId = LaserPrinter });
        await using var harness = CreateHarness(data);
        object[] changes = [new { remove_category = new { category = "Printers" } }];

        // Act
        var dryRun = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);
        var applied = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes, dryRun: false);

        // Assert
        var warnings = GetWarnings(dryRun.EnsureSucceeded().Json);
        Assert.Contains("Removing category 'Printers' deletes 1 subcategory and 2 products with 1 variation; it cannot be undone.", warnings);
        Assert.Contains("These categories are linked into catalog 'Virtual V' (1 link): the link goes with them, and that catalog no longer shows them.", warnings);
        Assert.Equal("removed", GetTo(dryRun.Json, "category 'Printers'"));

        applied.EnsureSucceeded();
        Assert.Equal([$"delete categories {PrintersX}"], data.Writes);
        Assert.DoesNotContain(data.Categories, x => x.CatalogId == CatalogX);
    }

    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategoryWithoutTheDeletePermission_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var user = McpTestUser.Create("no-delete").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update",
            "catalog:categories:create", .. GlobalPropertyPermissions]);

        // Act
        var result = await ApplyAsync(harness, user, CatalogX, new object[] { new { remove_category = new { category = "Printers" } } });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("Your catalog:categories:delete permission does not cover catalog 'Office X'.", result.Error);
        Assert.Contains("Your catalog:products:delete permission does not cover catalog 'Office X': removing category 'Printers' deletes the products " +
            "filed under it.", result.Error);
        Assert.Empty(data.Writes);
    }

    [Fact]
    public async Task ApplyCatalogChanges_RemovingADictionaryProperty_CountsItsValues()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-finish", "finish", PrintersX, PropertyValueType.ShortText, dictionary: true));
        data.DictionaryItems.Add(new PropertyDictionaryItem { Id = "d-matte", PropertyId = "p-finish", Alias = "Matte" });
        data.DictionaryItems.Add(new PropertyDictionaryItem { Id = "d-glossy", PropertyId = "p-finish", Alias = "Glossy" });
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_property = new { property = "finish" } } });

        // Assert
        Assert.Contains("Its 2 dictionary values go with it.", GetWarnings(result.EnsureSucceeded().Json));
    }

    // A subcategory's own products, and a variation filed elsewhere that goes with its product; not the parent's products.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingASubcategory_CountsWhatGoesWithIt()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(new CatalogProduct { Id = "x-p1-red", Code = "X-100-RED", Name = "Laser printer, red", CatalogId = CatalogX, CategoryId = PrintersX, MainProductId = LaserPrinter });
        data.Properties.Add(CreateProperty("p-tray", "tray", LaserX, PropertyValueType.Integer));
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_category = new { category = "Printers > Laser" } } });

        // Assert
        Assert.Contains("Removing category 'Printers > Laser' deletes 1 product with 1 variation and 1 property defined on it (tray); it cannot be undone.",
            GetWarnings(result.EnsureSucceeded().Json));
    }

    // V and Y are no catalogs B may read: their links go too, said once, neither named nor counted. B may delete Y's products,
    // which removing the link of Y's Drill needs, as remove_link does.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategory_BuilderOfX_CountsNoLinkOfACatalogItMayNotRead()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = Drill, ListEntryType = nameof(CatalogProduct), CatalogId = CatalogX, CategoryId = PrintersX });
        await using var harness = CreateHarness(data);
        var builder = McpTestUser.Create("builder-of-x").WithPermissions(["catalog:access", "store:read", .. GlobalPropertyPermissions])
            .WithScopedPermission("catalog:products:delete", CatalogScope, CatalogY);
        foreach (var permission in CatalogReadPermissions.Concat(BuildPermissions))
        {
            builder.WithScopedPermission(permission, CatalogScope, CatalogX);
        }

        // Act
        var result = await ApplyAsync(harness, builder, CatalogX, new object[] { new { remove_category = new { category = "Printers" } } });

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Contains("It also deletes products or links of catalogs you may not read: they are not counted here.", GetWarnings(json));
        Assert.DoesNotContain("Virtual V", result.Text);
        AssertNoLeak(result);
    }

    // Printers' link into V's Office names X as its target catalog, as the API saves it: the storefront follows the link's
    // category, so the removal is counted as a link into V.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategory_CountsALinkUnderItsTargetCategorysCatalog()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.First(x => x.ListEntryId == PrintersX).CatalogId = CatalogX;
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_category = new { category = "Printers" } } });

        // Assert
        var warnings = GetWarnings(result.EnsureSucceeded().Json);
        Assert.Contains("These categories are linked into catalog 'Virtual V' (1 link): the link goes with them, and that catalog no longer shows them.", warnings);
        Assert.DoesNotContain(warnings, x => x.Contains("linked into catalog 'Office X'"));
    }

    // catalog:read granted globally and catalog:categories:read limited to V: the categories of Y are the user's through the
    // fallback to catalog:read, so Y's category linked into Printers is counted and named, as V's link out of it is.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategory_CountsTheLinksOfEveryCatalogTheUserMayRead()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = ToolsY, ListEntryType = nameof(Category), CatalogId = CatalogX, CategoryId = PrintersX });
        await using var harness = CreateHarness(data);
        var builder = McpTestUser.Create("builder-reading-categories-of-v")
            .WithPermissions(["catalog:access", "store:read", "catalog:read", "catalog:products:read", .. BuildPermissions, .. GlobalPropertyPermissions])
            .WithScopedPermission("catalog:categories:read", CatalogScope, CatalogV);

        // Act
        var result = await ApplyAsync(harness, builder, CatalogX, new object[] { new { remove_category = new { category = "Printers" } } });

        // Assert
        var warnings = GetWarnings(result.EnsureSucceeded().Json);
        Assert.Contains("These categories are linked into catalog 'Virtual V' (1 link): the link goes with them, and that catalog no longer shows them.", warnings);
        Assert.Contains("1 category of catalog 'LEAK-Y Catalog' linked into them loses its link, and stays in its own catalog.", warnings);
        Assert.DoesNotContain("It also deletes products or links of catalogs you may not read: they are not counted here.", warnings);
    }

    // Removing a category removes the links of the products linked into it, which remove_link removes only with
    // catalog:products:delete on the product's catalog: a builder of X with catalog:categories:delete but without it is
    // refused for X's own X-200 linked into the empty Inkjet; with it, the removal passes.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategory_NeedsTheProductsDeleteOfTheProductsLinkedIntoIt()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Categories.Add(new Category { Id = "x-inkjet", Code = "inkjet", Name = "Inkjet", CatalogId = CatalogX, ParentId = PrintersX, IsActive = true });
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = OldPrinter, ListEntryType = nameof(CatalogProduct), CatalogId = CatalogX, CategoryId = "x-inkjet" });
        await using var harness = CreateHarness(data);
        var remover = McpTestUser.Create("category-remover-of-x").WithPermissions("catalog:access", "store:read");
        foreach (var permission in CatalogReadPermissions.Concat(["catalog:update", "catalog:categories:delete"]))
        {
            remover.WithScopedPermission(permission, CatalogScope, CatalogX);
        }

        object[] changes = [new { remove_category = new { category = "Printers > Inkjet" } }];

        // Act
        var refused = await ApplyAsync(harness, remover, CatalogX, changes);
        var allowed = await ApplyAsync(harness, remover.WithScopedPermission("catalog:products:delete", CatalogScope, CatalogX), CatalogX, changes);

        // Assert
        Assert.Equal("Your catalog:products:delete permission does not cover catalog 'Office X': removing category 'Printers > Inkjet' removes the " +
            "links of its products linked into it, which needs it, as remove_link does.", refused.Error);
        allowed.EnsureSucceeded();
        Assert.Empty(data.Writes);
    }

    // A category removed earlier in the call is gone for the changes after it, by id too; its name is free again.
    [Fact]
    public async Task ApplyCatalogChanges_ACategoryRemovedEarlier_IsGoneForTheChangesAfter()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] renameAfter = [new { remove_category = new { category = "Printers > Laser" } }, new { rename_category = new { category = LaserX, name = "Lasers" } }];
        object[] addAfter = [new { remove_category = new { category = "Printers > Laser" } }, new { add_category = new { parent = "Printers", name = "Laser" } }];

        // Act
        var renamed = await ApplyAsync(harness, CatalogBuilder(), CatalogX, renameAfter);
        var added = await ApplyAsync(harness, CatalogBuilder(), CatalogX, addAfter);

        // Assert
        Assert.False(renamed.Succeeded);
        Assert.Contains($"change 2 (rename_category): Category '{LaserX}' was not found in catalog 'Office X'.", renamed.Error);
        added.EnsureSucceeded();
    }

    [Fact]
    public async Task ApplyCatalogChanges_APropertyRemovedEarlier_IsGoneForTheChangesAfter()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-color", "color", PrintersX, PropertyValueType.ShortText));
        await using var harness = CreateHarness(data);
        object[] changes =
        [
            new { remove_property = new { category = "Printers", property = "color" } },
            new { change_property = new { category = "Printers", property = "color", required = true } },
        ];

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("change 2 (change_property): category 'Printers' has no property named 'color'.", result.Error);
    }

    // The index lists products of a catalog linked into X under X too, so the values of X's products cannot be told apart.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingAPropertyOfACatalogOthersLinkInto_SaysItsValuesAreNotCounted()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = ToolsY, ListEntryType = nameof(Category), CatalogId = CatalogX });
        data.Properties.Add(CreateProperty("p-weight", "weight", PrintersX, PropertyValueType.Number));
        data.PropertyValues.Add(new TestPropertyValue { ItemId = LaserPrinter, Name = "weight", Value = 2m });
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_property = new { property = "weight" } } });

        // Assert
        Assert.Contains("Its values on the catalog's products and variations go with it; the search index cannot count them here.",
            GetWarnings(result.EnsureSucceeded().Json));
    }

    // A link into a category of X that names Y as its target catalog, as the API saves it: the storefront follows the
    // category, so the index lists the linked products under X, and the values of X's products cannot be told apart.
    [Theory]
    [InlineData(nameof(Category), ToolsY)]
    [InlineData(nameof(CatalogProduct), Drill)]
    public async Task ApplyCatalogChanges_RemovingAPropertyOfACatalogOthersLinkIntoACategoryOf_SaysItsValuesAreNotCounted(string linkedType, string linkedId)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = linkedId, ListEntryType = linkedType, CatalogId = CatalogY, CategoryId = PrintersX });
        data.Properties.Add(CreateProperty("p-weight", "weight", PrintersX, PropertyValueType.Number));
        data.PropertyValues.Add(new TestPropertyValue { ItemId = LaserPrinter, Name = "weight", Value = 2m });
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_property = new { property = "weight" } } });

        // Assert
        Assert.Contains("Its values on the catalog's products and variations go with it; the search index cannot count them here.",
            GetWarnings(result.EnsureSucceeded().Json));
    }

    // The index keeps false and no value alike: true is counted.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingABooleanProperty_CountsTheProductsThatShowTrue()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-duplex", "duplex", PrintersX, PropertyValueType.Boolean));
        data.PropertyValues.Add(new TestPropertyValue { ItemId = LaserPrinter, Name = "duplex", Value = true });
        data.PropertyValues.Add(new TestPropertyValue { ItemId = OldPrinter, Name = "duplex", Value = true });
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_property = new { property = "duplex" } } });

        // Assert
        Assert.Contains("2 products and variations of the catalog show true for it in the search index; its values go with it.",
            GetWarnings(result.EnsureSucceeded().Json));
    }

    // A product of Y filed under a category of X goes with the category (REST checks only the categories): B may not delete
    // it, so the removal is refused without naming or counting it.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategoryWithProductsOfY_IsRefusedForBuilderOfXWithoutNamingThem()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(new CatalogProduct { Id = "LEAK-Y-p9", Code = "LEAK-Y-900", Name = "LEAK-Y filed", CatalogId = CatalogY, CategoryId = PrintersX });
        await using var harness = CreateHarness(data);
        object[] changes = [new { remove_category = new { category = "Printers" } }];

        // Act
        var ofB = await ApplyAsync(harness, BuilderOf(CatalogX), CatalogX, changes);
        var ofA = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);

        // Assert
        Assert.False(ofB.Succeeded);
        Assert.Contains("Removing category 'Printers' also deletes products of other catalogs filed under it, which your catalog:products:delete " +
            "permission does not cover.", ofB.Error);
        AssertNoLeak(ofB);
        Assert.Contains("It also deletes 1 product or variation of catalog 'LEAK-Y Catalog' filed under these categories.", GetWarnings(ofA.EnsureSucceeded().Json));
        Assert.Empty(data.Writes);
    }

    // A category without subcategories goes alone: every warning about its links and the products of other catalogs
    // speaks of it in the singular, in the dry run and in the approved run.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategoryWithoutSubcategories_SpeaksOfItInTheSingular()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = LaserX, ListEntryType = nameof(Category), CatalogId = CatalogV, CategoryId = OfficeV });
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = ToolsY, ListEntryType = nameof(Category), CatalogId = CatalogX, CategoryId = LaserX });
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = Drill, ListEntryType = nameof(CatalogProduct), CatalogId = CatalogX, CategoryId = LaserX });
        data.Products.Add(new CatalogProduct { Id = "LEAK-Y-p9", Code = "LEAK-Y-900", Name = "LEAK-Y filed", CatalogId = CatalogY, CategoryId = LaserX });
        await using var harness = CreateHarness(data);
        object[] changes = [new { remove_category = new { category = "Printers > Laser" } }];

        // Act
        var dryRun = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);
        var approved = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes, dryRun: false);

        // Assert
        var warnings = GetWarnings(dryRun.EnsureSucceeded().Json);
        Assert.Contains("This category is linked into catalog 'Virtual V' (1 link): the link goes with it, and that catalog no longer shows it.", warnings);
        Assert.Contains("1 category of catalog 'LEAK-Y Catalog' linked into it loses its link, and stays in its own catalog.", warnings);
        Assert.Contains("1 product of catalog 'LEAK-Y Catalog' linked into it loses its link, and stays where it is filed.", warnings);
        Assert.Contains("It also deletes 1 product or variation of catalog 'LEAK-Y Catalog' filed under this category.", warnings);
        var approvedWarnings = GetWarnings(approved.EnsureSucceeded().Json);
        Assert.Contains("It also deletes products of other catalogs filed under this category.", approvedWarnings);
        Assert.Contains("The links into and out of this category go with it.", approvedWarnings);
    }

    // The approved run's answer is kept for the requester: of other catalogs it names and counts nothing.
    [Fact]
    public async Task ApplyCatalogChanges_ApprovedRemoval_NamesAndCountsOnlyTheCatalogsOwn()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(new CatalogProduct { Id = "LEAK-Y-p9", Code = "LEAK-Y-900", Name = "LEAK-Y filed", CatalogId = CatalogY, CategoryId = PrintersX });
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_category = new { category = "Printers" } } }, dryRun: false);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Contains("It also deletes products of other catalogs filed under these categories.", GetWarnings(json));
        Assert.Contains("The links into and out of these categories go with them.", GetWarnings(json));
        Assert.Equal("2 stores", json.GetProperty("sold_by").GetString());
        Assert.DoesNotContain("Virtual V", result.Text);
        AssertNoLeak(result);
    }

    [Fact]
    public async Task ApplyCatalogChanges_MovingACategoryUnderItsOwnSubcategory_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { move_category = new { category = "Printers", parent = "Printers > Laser" } } });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("category 'Printers' cannot go under itself or one of its own subcategories.", result.Error);
    }

    [Fact]
    public async Task ApplyCatalogChanges_AChangeThatChangesNothing_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { rename_category = new { category = LaserX, name = "Laser" } } });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("change 1 (rename_category): It changes nothing: category 'Printers > Laser' is named so already.", result.Error);
    }

    [Fact]
    public async Task ApplyCatalogChanges_AnUnknownOperationOrTwoOperationsInOneChange_AreRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] changes =
        [
            new { rename = new { category = "Printers", name = "Print" } },
            new { add_category = new { name = "A" }, remove_category = new { category = "Printers" } },
            new { add_category = new { name = "B", parent_id = "x" } },
        ];

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("changes[0]: 'rename' is not an operation.", result.Error);
        Assert.Contains("changes[1]: a change is an object with one key", result.Error);
        Assert.Contains("changes[2].add_category", result.Error);
    }

    // Values are deleted by name in the whole catalog: the preview counts the products that show one, and names the other
    // property of that name.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingAProperty_CountsItsValuesAndNamesThePropertiesOfTheSameName()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Categories.Add(new Category { Id = "x-scanners", Name = "Scanners", CatalogId = CatalogX, IsActive = true });
        data.Properties.Add(CreateProperty("p-color", "color", PrintersX, PropertyValueType.ShortText));
        data.Properties.Add(CreateProperty("p-scanner-color", "color", "x-scanners", PropertyValueType.ShortText));
        data.PropertyValues.Add(new TestPropertyValue { ItemId = LaserPrinter, Name = "color", Value = "Black" });
        await using var harness = CreateHarness(data);
        object[] changes = [new { remove_property = new { category = "Printers", property = "color" } }];

        // Act
        var dryRun = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);
        var applied = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes, dryRun: false);

        // Assert
        var warnings = GetWarnings(dryRun.EnsureSucceeded().Json);
        Assert.Contains("1 product or variation of the catalog shows a value of it in the search index; its value goes with it.", warnings);
        Assert.Contains("The platform deletes values by name in the whole catalog, so the 'color' properties of category 'Scanners' lose their values too.", warnings);
        Assert.Contains("It cannot be undone.", warnings);
        applied.EnsureSucceeded();
        Assert.Equal(["delete property color with its values"], data.Writes);
    }

    // Two ranges around 0 cover every number: a negative value counts too.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingANumberProperty_CountsEveryValue()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-weight", "weight", PrintersX, PropertyValueType.Number));
        data.PropertyValues.Add(new TestPropertyValue { ItemId = LaserPrinter, Name = "weight", Value = -1.5m });
        data.PropertyValues.Add(new TestPropertyValue { ItemId = OldPrinter, Name = "weight", Value = 0m });
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_property = new { property = "weight" } } });

        // Assert
        Assert.Contains("2 products and variations of the catalog show a value of it in the search index; their values go with it.",
            GetWarnings(result.EnsureSucceeded().Json));
    }

    // A text needs a wildcard, which Azure AI Search does not take: the preview says its values are not counted.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingATextPropertyOnAzure_SaysItsValuesAreNotCounted()
    {
        // Arrange
        var data = new CatalogToolsTestData { SearchProvider = "AzureSearch" };
        data.Properties.Add(CreateProperty("p-color", "color", PrintersX, PropertyValueType.ShortText));
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, new object[] { new { remove_property = new { property = "color" } } });

        // Assert
        Assert.Contains("Its values on the catalog's products and variations go with it; the search index cannot count them here.",
            GetWarnings(result.EnsureSucceeded().Json));
    }

    [Fact]
    public async Task ApplyCatalogChanges_ChangingAProperty_RemovesAValueAndCountsWhereItIsSet()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-finish", "finish", PrintersX, PropertyValueType.ShortText, dictionary: true));
        data.DictionaryItems.Add(new PropertyDictionaryItem { Id = "d-matte", PropertyId = "p-finish", Alias = "Matte", SortOrder = 0 });
        data.DictionaryItems.Add(new PropertyDictionaryItem { Id = "d-glossy", PropertyId = "p-finish", Alias = "Glossy", SortOrder = 1 });
        data.PropertyValues.Add(new TestPropertyValue { ItemId = OldPrinter, Name = "finish", Value = "Glossy", DictionaryItemId = "d-glossy" });
        await using var harness = CreateHarness(data);
        object[] changes =
        [
            new { change_property = new { category = "Printers", property = "finish", display_name = "Finish", required = true, add_values = new[] { "Satin" }, remove_values = new[] { "glossy" } } },
        ];

        // Act
        var dryRun = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);
        var applied = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes, dryRun: false);

        // Assert
        var json = dryRun.EnsureSucceeded().Json;
        const string label = "property 'finish' of category 'Printers'";
        Assert.Equal([$"{label}: display_name", $"{label}: required", $"{label}: values", $"{label}: values"], GetFields(json));
        Assert.Contains("The value 'Glossy' goes from the 1 product or variation it is set on; it cannot be undone.", GetWarnings(json));
        applied.EnsureSucceeded();
        Assert.Equal(["save properties finish", "save values Satin", "delete values Glossy"], data.Writes);
        var finish = data.Properties.Single();
        Assert.Equal((true, "Finish"), (finish.Required, Assert.Single(finish.DisplayNames).Name));
        Assert.Equal(2, data.DictionaryItems.Single(x => x.Alias == "Satin").SortOrder);
    }

    [Fact]
    public async Task ApplyCatalogChanges_ChangingValuesWithoutTheirPermission_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-finish", "finish", PrintersX, PropertyValueType.ShortText, dictionary: true));
        await using var harness = CreateHarness(data);
        var user = McpTestUser.Create("no-dictionary").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, .. BuildPermissions,
            "catalog:metadata-property:edit"]);

        // Act
        var result = await ApplyAsync(harness, user, CatalogX, new object[] { new { change_property = new { property = "finish", add_values = _satin } } });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("Dictionary values need catalog:dictionary-property:edit", result.Error);
    }

    [Fact]
    public async Task ApplyCatalogChanges_AddingAPropertyTheCategoryInherits_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-brand", "brand", PrintersX, PropertyValueType.ShortText));
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX,
            new object[] { new { add_property = new { category = "Printers > Laser", property = new { name = "brand" } } } });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("category 'Printers > Laser' inherits a property named 'brand' from category 'Printers': a category has it once.", result.Error);
    }

    // The removal's figures come from the database, which does not have the changes planned under the category.
    [Fact]
    public async Task ApplyCatalogChanges_RemovingACategoryAnEarlierChangeWorksUnder_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] changes =
        [
            new { add_category = new { parent = "Printers > Laser", name = "Color" } },
            new { remove_category = new { category = "Printers" } },
        ];

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("change 2 (remove_category): An earlier change of this call works under category 'Printers'", result.Error);
    }

    [Fact]
    public async Task ApplyCatalogChanges_BuilderOfX_GetsTheAnswerOfAnUnknownCategoryForACategoryOfY()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var ofY = await ApplyAsync(harness, BuilderOf(CatalogX), CatalogX, new object[] { new { rename_category = new { category = ToolsY, name = "Tools" } } });
        var unknown = await ApplyAsync(harness, BuilderOf(CatalogX), CatalogX, new object[] { new { rename_category = new { category = "nope-category", name = "Tools" } } });

        // Assert
        Assert.False(ofY.Succeeded);
        Assert.Equal(unknown.Error, ofY.Error.Replace(ToolsY, "nope-category"));
    }

    // The answer never carries the exception's text, which the platform log has.
    [Fact]
    public async Task ApplyCatalogChanges_AFailureHalfWay_SaysWhatWasAppliedAndWhatWasNot()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.FailingSaves.Add("broken");
        await using var harness = CreateHarness(data);
        object[] changes =
        [
            new { add_category = new { parent = "Printers", name = "Inkjet" } },
            new { add_property = new { category = "Printers", property = new { name = "broken" } } },
            new { rename_category = new { category = "Printers > Laser", name = "Laser printers" } },
        ];

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX, changes, dryRun: false);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("Catalog 'Office X' is changed only in part. Applied: change 1 (add_category category 'Printers > Inkjet'). " +
            "Failed: change 2 (add_property property 'broken' of category 'Printers'): It could not be applied; the platform log has the details. " +
            "Not applied: 1 change after it. Nothing was rolled back.", result.Error);
        Assert.DoesNotContain("The database is not reachable.", result.Error);
        Assert.Equal(["save categories Inkjet"], data.Writes);
        Assert.Equal("Laser", data.GetCategory(LaserX).Name);
    }

    // A change saved in part says what was saved before the failure, and not the exception's text.
    [Fact]
    public async Task ApplyCatalogChanges_DictionaryValuesThatFail_SayThePropertyWasAdded()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.FailingSaves.Add("broken");
        await using var harness = CreateHarness(data);

        // Act
        var result = await ApplyAsync(harness, CatalogBuilder(), CatalogX,
            new object[] { new { add_property = new { category = "Printers", property = new { name = "color", values = _colorValues } } } }, dryRun: false);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("Failed: change 1 (add_property property 'color' of category 'Printers'): The properties were added, but not their dictionary values; " +
            "the platform log has the details.", result.Error);
        Assert.DoesNotContain("The database is not reachable.", result.Error);
        Assert.Equal(["save properties color"], data.Writes);
    }

    // dryRun false: the change as approved, run by its approver.
    private static Task<McpToolCallResult> SetupAsync(McpToolHarness harness, ClaimsPrincipal user, string catalogId, object[] categories, bool dryRun = true)
    {
        return RunAsync(harness, user, "setup_catalog", new { catalog_id = catalogId, categories, dryRun }, dryRun);
    }

    private static Task<McpToolCallResult> ApplyAsync(McpToolHarness harness, ClaimsPrincipal user, string catalogId, object[] changes, bool dryRun = true)
    {
        return RunAsync(harness, user, "apply_catalog_changes", new { catalog_id = catalogId, changes, dryRun }, dryRun);
    }

    private static Task<McpToolCallResult> RunAsync(McpToolHarness harness, ClaimsPrincipal user, string toolName, object arguments, bool dryRun)
    {
        return harness.CallAsync(user, toolName, arguments, dryRun ? null : new McpToolCallOptions { AsApprovedChange = true }, TestContext.Current.CancellationToken);
    }

    private static Property CreateProperty(string id, string name, string categoryId, PropertyValueType valueType, string catalogId = CatalogX, bool dictionary = false)
    {
        return new Property
        {
            Id = id,
            Name = name,
            CatalogId = catalogId,
            CategoryId = categoryId,
            Type = PropertyType.Product,
            ValueType = valueType,
            Dictionary = dictionary,
            DisplayNames = [],
        };
    }

    private static List<string> GetFields(JsonElement json)
    {
        return json.GetProperty("changes").EnumerateArray().Select(x => x.GetProperty("field").GetString()).ToList();
    }

    private static string GetTo(JsonElement json, string field)
    {
        return json.GetProperty("changes").EnumerateArray().First(x => x.GetProperty("field").GetString() == field).GetProperty("to").GetString();
    }

    private static List<string> GetWarnings(JsonElement json)
    {
        return json.GetProperty("warnings").EnumerateArray().Select(x => x.GetString()).ToList();
    }

    // No name, SKU or id of the catalog Y, in the answer or in the error.
    private static void AssertNoLeak(McpToolCallResult result)
    {
        Assert.DoesNotContain(Marker, result.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Marker, result.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }
}
