using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Testing;
using VirtoCommerce.Platform.Core.Common;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// create_virtual_catalog and apply_virtual_catalog_changes over the test data: the physical catalog X ('Office X': Printers
// > Laser, with X-100 in Laser and X-200 in Printers), Y marked LEAK-Y, and the virtual catalog V ('Virtual V'), whose own
// category Office links X's Printers and Y's Tools. Saves change the test data and are logged in Writes.
[Trait("Category", "Unit")]
public class VirtualCatalogToolsTests
{
    private const string Create = "create_virtual_catalog";
    private const string Apply = "apply_virtual_catalog_changes";

    // The languages of a new virtual catalog that the call names.
    private static readonly string[] _english = ["en-US"];

    // A new category's code and SEO record are slugs, which need the code pages the platform registers at startup.
    static VirtualCatalogToolsTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // A tree with an own category and its child, a link of each kind and a link into the root.
    private static readonly object _promo = new
    {
        name = "Promo",
        categories = new object[]
        {
            new
            {
                name = "Printing",
                links = new object[] { new { category = "Office X > Printers" } },
                children = new object[] { new { name = "Fast", links = new object[] { new { sku = "X-100", catalog = "Office X" } } } },
            },
        },
        links = new object[] { new { category = LaserX } },
    };

    // The catalog manager role's catalog permissions, granted globally.
    private static ClaimsPrincipal VirtualBuilder()
    {
        return McpTestUser.Create("virtual-builder").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:create",
            "catalog:update", "catalog:delete", "catalog:categories:create", "catalog:categories:link", "catalog:products:link"]);
    }

    // A builder of V only: every catalog permission it needs, limited to V.
    private static McpTestUser BuilderOfV()
    {
        var user = McpTestUser.Create("builder-of-v").WithPermissions("catalog:access", "store:read");

        foreach (var permission in CatalogReadPermissions.Concat(["catalog:update", "catalog:categories:delete"]))
        {
            user.WithScopedPermission(permission, CatalogScope, CatalogV);
        }

        return user;
    }

    // A builder of V who links X's categories: catalog:categories:read and catalog:categories:link on X, not X's products.
    private static McpTestUser LinkerOfX()
    {
        var user = McpTestUser.Create("linker-of-x").WithPermissions("catalog:access", "store:read");

        foreach (var permission in CatalogReadPermissions.Append("catalog:update"))
        {
            user.WithScopedPermission(permission, CatalogScope, CatalogV);
        }

        return user.WithScopedPermission("catalog:categories:read", CatalogScope, CatalogX).WithScopedPermission("catalog:categories:link", CatalogScope, CatalogX);
    }

    [Fact]
    public async Task Tools_AreVisible_WithCatalogCreate_AndCatalogUpdate()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var builder = harness.GetVisibleToolNames(VirtualBuilder());
        var updater = harness.GetVisibleToolNames(McpTestUser.WithPermissions("updater", "catalog:read", "catalog:update"));

        // Assert
        Assert.Contains(Create, builder);
        Assert.Contains(Apply, builder);
        Assert.DoesNotContain(Create, updater);
        Assert.Contains(Apply, updater);
    }

    // The dry run previews the catalog, its categories and each link with the products it brings in, and saves nothing.
    [Fact]
    public async Task Create_DryRun_PreviewsTheCatalogItsCategoriesAndLinks_AndSavesNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, _promo, dryRun: true);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Empty(data.Writes);
        // A dry run's id is not the one the catalog will have: the answer leaves it out.
        var objectId = json.TryGetProperty("object_id", out var id) ? id.ValueKind : JsonValueKind.Null;
        Assert.Equal(("create", JsonValueKind.Null), (json.GetProperty("action").GetString(), objectId));
        Assert.Equal(
        [
            "virtual catalog 'Promo': created",
            "virtual catalog 'Promo': languages: en-US (default)",
            "category 'Printing': added",
            "category 'Printing > Fast': added",
            "catalog 'Promo': link: category 'Printers > Laser' of catalog 'Office X': 1 product",
            "category 'Printing': link: category 'Printers' of catalog 'Office X': 2 products",
            "category 'Printing > Fast': link: product 'X-100' of catalog 'Office X'",
        ], GetRows(json));
        Assert.Equal("Creates 1 virtual catalog; adds 2 categories and 3 links.", json.GetProperty("summary").GetString());
    }

    // The approved run creates the catalog, then its categories, then the links, which are saved with what they link, as the
    // links API saves them; it changes no store.
    [Fact]
    public async Task Create_Approved_SavesTheCatalogItsCategoriesAndLinks_AndChangesNoStore()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, _promo, dryRun: false);

        // Assert
        var json = result.EnsureSucceeded().Json;
        var catalog = data.Catalogs.Single(x => x.Name == "Promo");
        Assert.True(catalog.IsVirtual);
        // Every link brings objects of X, whose default language the catalog takes once.
        Assert.Equal(("en-US", true, "catalog"), (catalog.Languages.Single().LanguageCode, catalog.Languages.Single().IsDefault, catalog.SeoInfos.Single().SemanticUrl));
        Assert.Equal(["save catalogs Promo", "save categories Printing", "save categories Fast", "save products X-100", "save categories Printers, Laser"],
            data.Writes);

        var printing = data.Categories.Single(x => x.Name == "Printing");
        var fast = data.Categories.Single(x => x.Name == "Fast");
        Assert.Equal((catalog.Id, printing.Id), (fast.CatalogId, fast.ParentId));
        Assert.Contains(data.CategoryLinks, x => x.ListEntryId == LaserX && x.CatalogId == catalog.Id && x.CategoryId == null);
        Assert.Contains(data.CategoryLinks, x => x.ListEntryId == PrintersX && x.CatalogId == catalog.Id && x.CategoryId == printing.Id);
        Assert.Contains(data.CategoryLinks, x => x.ListEntryId == LaserPrinter && x.ListEntryType == nameof(CatalogProduct) && x.CategoryId == fast.Id);

        Assert.Equal(catalog.Id, json.GetProperty("object_id").GetString());
        Assert.StartsWith($"Applied. Give the virtual catalog to a store with store setup: apply_store_setup with the section catalog: {{ \"id\": \"{catalog.Id}\" }}",
            json.GetProperty("next_step").GetString());
        Assert.DoesNotContain(data.Writes, x => x.StartsWith("save store", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "category": "Office", "catalog": "Virtual V" }""", "Catalog 'Virtual V' is a virtual catalog: a link brings in categories and products of physical catalogs only, so no link can close a loop.")]
    [InlineData("""{ "category": "v-office" }""", "Category 'Office' belongs to a virtual catalog: a link brings in categories and products of physical catalogs only, so no link can close a loop.")]
    [InlineData("""{ "sku": "X-100" }""", "The link of SKU 'X-100' needs catalog: the id or name of the product's catalog, as a SKU is unique in its catalog only.")]
    [InlineData("""{ "sku": "X-999", "catalog": "catalog-x" }""", "SKU 'X-999' is not among the products you may read in catalog 'Office X'.")]
    [InlineData("""{ "category": "Printers", "sku": "X-100", "catalog": "Office X" }""", "A link names a category or a product, one of them: { \"category\": \"Printers > Inkjet\", \"catalog\": \"MFD\" } or { \"sku\": \"HP-M404DN\", \"catalog\": \"MFD\" }.")]
    [InlineData("""{ "category": "Office X >" }""", "'Office X >' names no category: give its path after its catalog, such as 'MFD > Inkjet Printers'.")]
    [InlineData("""{ "category": "Printers", "catalog": "Nope" }""", "Catalog 'Nope' is not among the catalogs you may read. get_catalog_overview names the catalogs of the stores you manage.")]
    public async Task Create_ALinkItCannotMake_IsRefused(string linkJson, string expected)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var arguments = new { name = "Promo", languages = new[] { "en-US" }, links = new[] { JsonDocument.Parse(linkJson).RootElement } };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);

        // Assert
        Assert.Equal(McpToolCallOutcome.Failed, result.Outcome);
        Assert.Contains($"a link into catalog 'Promo': {expected}", result.Error);
        Assert.Empty(data.Writes);
    }

    // A variation comes with its product: the links API links products without their variations.
    [Fact]
    public async Task Create_AVariation_IsRefused_AndSoIsTheSameLinkTwice()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var variation = data.GetProduct(LaserPrinter).CloneTyped();
        variation.Id = "x-p1-red";
        variation.Code = "X-100-RED";
        variation.MainProductId = LaserPrinter;
        data.Products.Add(variation);
        await using var harness = CreateHarness(data);
        var arguments = new
        {
            name = "Promo",
            links = new object[] { new { sku = "X-100-RED", catalog = "Office X" }, new { category = LaserX }, new { category = "Office X > Printers > Laser" } },
        };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);

        // Assert
        Assert.Contains("SKU 'X-100-RED' is a variation: link its product, which brings its variations with it.", result.Error);
        Assert.Contains("It changes nothing: category 'Printers > Laser' of catalog 'Office X' is linked into catalog 'Promo' already.", result.Error);
    }

    [Theory]
    [InlineData(null, "Office X", "A virtual catalog needs a language: send languages, or links, whose catalogs' default languages it takes.")]
    [InlineData("xx-XX", "Office X", "Language 'xx-XX' is not one of the platform's languages: en-US, de-DE, fr-FR.")]
    [InlineData("de-DE,DE-de", "Office X", "Language 'de-DE' is named twice: a catalog has each language once.")]
    [InlineData("en-US", "", "name is required: the virtual catalog's name, at most 128 characters.")]
    public async Task Create_WithoutALanguageOrAName_IsRefused(string languages, string name, string expected)
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var arguments = new { name, languages = languages?.Split(','), links = new object[] { new { sku = "X-999", catalog = "Office X" } } };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);

        // Assert
        Assert.Equal(expected, result.Error);
    }

    // The catalogs table holds names of up to 128 characters.
    [Fact]
    public async Task Create_ANameLongerThanTheColumn_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var arguments = new { name = new string('n', 129), languages = new[] { "en-US" }, links = new object[] { new { category = LaserX } } };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);

        // Assert
        Assert.Equal("name is required: the virtual catalog's name, at most 128 characters.", result.Error);
    }

    // Languages given are spelled as the platform spells them, the first one the default.
    [Fact]
    public async Task Create_TheLanguagesGiven_TheFirstIsTheDefault()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var arguments = new { name = "Promo", languages = new[] { "de-de", "en-US" }, categories = new object[] { new { name = "Deals" } } };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: false);

        // Assert
        result.EnsureSucceeded();
        var catalog = data.Catalogs.Single(x => x.Name == "Promo");
        Assert.Equal(["de-DE True", "en-US False"], catalog.Languages.Select(x => $"{x.LanguageCode} {x.IsDefault}"));
    }

    // Without languages, the catalog takes the default languages of the catalogs its links bring objects from, also a link of a
    // category deep in the tree.
    [Fact]
    public async Task Create_WithoutLanguages_TakesTheLinkedCatalogsDefaults()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.GetCatalog(CatalogX).Languages = [new CatalogLanguage { LanguageCode = "de-DE", IsDefault = true }, new CatalogLanguage { LanguageCode = "en-US" }];
        await using var harness = CreateHarness(data);
        var arguments = new
        {
            name = "Promo",
            categories = new object[] { new { name = "Deals", children = new object[] { new { name = "Top", links = new object[] { new { sku = "X-100", catalog = "Office X" } } } } } },
        };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);

        // Assert
        Assert.Contains("virtual catalog 'Promo': languages: de-DE (default)", GetRows(result.EnsureSucceeded().Json));
    }

    // One category may show in several places of a virtual catalog: each is a link of its own.
    [Fact]
    public async Task Create_OneCategoryLinkedIntoTwoPlaces_IsTwoLinks()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var arguments = new
        {
            name = "Promo",
            categories = new object[] { new { name = "Deals", links = new object[] { new { category = LaserX } } } },
            links = new object[] { new { category = LaserX } },
        };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);

        // Assert
        Assert.Equal("Creates 1 virtual catalog; adds 1 category and 2 links.", result.EnsureSucceeded().Json.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task Create_TwoSiblingsOfOneName_AreRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var arguments = new { name = "Promo", languages = new[] { "en-US" }, categories = new object[] { new { name = "Deals" }, new { name = "DEALS" } } };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);

        // Assert
        Assert.Contains("category 'DEALS': catalog 'Promo' already has a category named 'DEALS'.", result.Error);
    }

    // A catalog name two catalogs share names neither: the refusal gives their ids.
    [Fact]
    public async Task Create_ACatalogNameTwoCatalogsHave_IsRefusedWithTheirIds()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Catalogs.Add(new Catalog { Id = "catalog-x2", Name = "Office X", Languages = [new CatalogLanguage { LanguageCode = "en-US", IsDefault = true }] });
        await using var harness = CreateHarness(data);
        var arguments = new { name = "Promo", languages = new[] { "en-US" }, links = new object[] { new { category = "Printers", catalog = "Office X" } } };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);

        // Assert
        Assert.Contains("2 catalogs are named 'Office X': give the id of one of catalog-x, catalog-x2.", result.Error);
    }

    // A name that several catalogs or categories share is refused: the dry run gives their ids; the approved run's answer is
    // kept for the requester, and the approver may read catalogs the requester may not, so it counts them.
    [Fact]
    public async Task Apply_Approved_ANameSeveralShare_IsRefusedWithTheirCountOnly()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Catalogs.Add(new Catalog { Id = "catalog-x2", Name = "Office X", Languages = [new CatalogLanguage { LanguageCode = "en-US", IsDefault = true }] });
        data.Categories.Add(new Category { Id = "x-printers-2", Code = "printers-2", Name = "Printers", CatalogId = CatalogX, IsActive = true });
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = "x-printers-2", ListEntryType = nameof(Category), CatalogId = CatalogV, CategoryId = OfficeV });
        await using var harness = CreateHarness(data);
        var changes = new object[]
        {
            new { add_link = new { category = "Printers", catalog = "Office X" } },
            new { add_link = new { category = "Printers", catalog = CatalogX } },
            new { add_link = new { into = "Office > Printers", category = LaserX } },
        };

        // Act
        var dryRun = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes }, dryRun: true);
        var approved = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes }, dryRun: false);

        // Assert
        Assert.Contains("2 catalogs are named 'Office X': give the id of one of catalog-x, catalog-x2.", dryRun.Error);
        Assert.Contains("'Printers' names 2 categories: give the id of one of x-printers, x-printers-2.", dryRun.Error);
        Assert.Contains("'Office > Printers' names 2 categories: give the id of one of x-printers, x-printers-2.", dryRun.Error);
        Assert.Contains("change 1 (add_link): 2 catalogs are named 'Office X': give the id of one of them.", approved.Error);
        Assert.Contains("change 2 (add_link): 'Printers' names 2 categories: give the id of one of them.", approved.Error);
        Assert.Contains("change 3 (add_link): 'Office > Printers' names 2 categories: give the id of one of them.", approved.Error);
        Assert.DoesNotContain("x-printers", approved.Error);
        Assert.DoesNotContain("catalog-x", approved.Error);
    }

    // The links are saved after the catalog and its categories: a failure among them leaves the catalog, which the answer names
    // with its id, so the rest is sent with apply_virtual_catalog_changes.
    [Fact]
    public async Task Create_ALinkSaveThatFails_NamesTheCatalogItCreated()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.FailingSaves.Add("X-100");
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, _promo, dryRun: false);

        // Assert
        var catalog = data.Catalogs.Single(x => x.Name == "Promo");
        Assert.Contains($"The virtual catalog exists, with id {catalog.Id}: send what was not applied with apply_virtual_catalog_changes.", result.Error);
        Assert.Contains("get_virtual_catalog shows the catalog as it is now.", result.Error);
    }

    // A catalog the user may not read is not named in the warning of a same-name catalog.
    [Fact]
    public async Task Create_TheNameOfACatalogTheUserMayNotRead_IsNotWarned()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var user = McpTestUser.Create("creator-of-x").WithPermissions("catalog:access", "catalog:create", "catalog:categories:create");
        foreach (var permission in CatalogReadPermissions.Concat(["catalog:categories:link"]))
        {
            user.WithScopedPermission(permission, CatalogScope, CatalogX);
        }

        // Act
        var result = await RunAsync(harness, user, Create, new { name = "LEAK-Y Catalog", links = new object[] { new { category = LaserX } } }, dryRun: true);

        // Assert
        Assert.DoesNotContain(GetWarnings(result.EnsureSucceeded().Json), x => x.Contains("exists already", System.StringComparison.Ordinal));
        Assert.DoesNotContain(CatalogY, result.Text);
    }

    [Fact]
    public async Task Create_NothingToBuild_OrMoreThanACallTakes_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var links = Enumerable.Range(0, 101).Select(_ => new { category = LaserX }).ToArray();

        // Act
        var empty = await RunAsync(harness, VirtualBuilder(), Create, new { name = "Promo", languages = _english }, dryRun: true);
        var tooMany = await RunAsync(harness, VirtualBuilder(), Create, new { name = "Promo", links }, dryRun: true);

        // Assert
        Assert.Equal("categories and links are both empty: a virtual catalog is built from its own categories and the links into them.", empty.Error);
        Assert.StartsWith("The tree has 0 categories and 101 links; a call takes at most 100 categories and 100 links.", tooMany.Error);
    }

    // A new catalog is in no catalog's scope: as the catalogs API, only a global catalog:create creates one.
    [Fact]
    public async Task Create_WithCatalogCreateLimitedToACatalog_IsForbidden()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var user = McpTestUser.Create("limited").WithPermissions(["catalog:access", .. CatalogReadPermissions]).WithScopedPermission("catalog:create", CatalogScope, CatalogX);

        // Act
        var result = await RunAsync(harness, user, Create, _promo, dryRun: true);

        // Assert
        Assert.Equal(McpToolCallOutcome.Forbidden, result.Outcome);
        Assert.Equal("Creating a catalog needs catalog:create, granted for every catalog: a new catalog is in no catalog's scope.", result.Error);
    }

    [Fact]
    public async Task Create_ANameACatalogHas_IsWarned()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Create, new { name = "office x", links = new object[] { new { category = LaserX } } }, dryRun: true);

        // Assert
        Assert.Contains("Catalog 'Office X' exists already, with id catalog-x: the new virtual catalog has the same name, and the same call repeated makes " +
            "another one.", GetWarnings(result.EnsureSucceeded().Json));
    }

    // The approved run's answer is kept for the requester, and the approver may read catalogs the requester may not: it names
    // no catalog of the same name. The dry run warns.
    [Fact]
    public async Task Create_Approved_NamesNoCatalogOfTheSameName()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var arguments = new { name = "office x", links = new object[] { new { category = LaserX } } };

        // Act
        var dryRun = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: true);
        var approved = await RunAsync(harness, VirtualBuilder(), Create, arguments, dryRun: false);

        // Assert
        Assert.Contains(GetWarnings(dryRun.EnsureSucceeded().Json), x => x.StartsWith("Catalog 'Office X' exists already", System.StringComparison.Ordinal));
        Assert.DoesNotContain(GetWarnings(approved.EnsureSucceeded().Json), x => x.Contains("exists already", System.StringComparison.Ordinal));
    }

    // A link added to an own category, and one taken out of it: the preview counts the products each brings in or takes out.
    [Fact]
    public async Task Apply_AddsAndRemovesLinks_AsTheLinksApiSavesThem()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var changes = new object[]
        {
            new { add_link = new { into = "Office", category = "Printers > Laser", catalog = CatalogX } },
            new { remove_link = new { from = "Office", category = "Office X > Printers" } },
            new { add_link = new { sku = "X-200", catalog = CatalogX } },
        };

        // Act
        var preview = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes }, dryRun: true);
        var applied = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes }, dryRun: false);

        // Assert
        Assert.Equal(
        [
            "category 'Office': link: category 'Printers > Laser' of catalog 'Office X': 1 product",
            "category 'Office': link: category 'Printers' of catalog 'Office X': 2 products -> removed",
            "catalog 'Virtual V': link: product 'X-200' of catalog 'Office X'",
        ], GetRows(preview.EnsureSucceeded().Json, withFrom: true));
        applied.EnsureSucceeded();
        Assert.Contains(data.CategoryLinks, x => x.ListEntryId == LaserX && x.CatalogId == CatalogV && x.CategoryId == OfficeV);
        Assert.DoesNotContain(data.CategoryLinks, x => x.ListEntryId == PrintersX && x.CategoryId == OfficeV);
        Assert.Contains(data.CategoryLinks, x => x.ListEntryId == OldPrinter && x.CatalogId == CatalogV && x.CategoryId == null);
        // Consecutive changes of one kind are saved together, as the links API saves its list.
        Assert.Equal(["save categories Laser", "save categories Printers", "save products X-200"], data.Writes);
        // The approved answer is kept for the requester: it counts nothing of other catalogs.
        Assert.Equal(
        [
            "category 'Office': link: category 'Printers > Laser' of catalog 'Office X'",
            "category 'Office': link: category 'Printers' of catalog 'Office X' -> removed",
            "catalog 'Virtual V': link: product 'X-200' of catalog 'Office X'",
        ], GetRows(applied.Json, withFrom: true));
    }

    // A link into an own category the same call adds names that category's id from its save.
    [Fact]
    public async Task Apply_ALinkIntoACategoryTheCallAdds_IsSavedWithItsNewId()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var changes = new object[]
        {
            new { add_category = new { name = "Deals" } },
            new { add_link = new { into = "Deals", category = LaserX } },
        };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes }, dryRun: false);

        // Assert
        result.EnsureSucceeded();
        var deals = data.Categories.Single(x => x.Name == "Deals");
        Assert.Equal(CatalogV, deals.CatalogId);
        Assert.Contains(data.CategoryLinks, x => x.ListEntryId == LaserX && x.CategoryId == deals.Id);
    }

    [Theory]
    [InlineData("""{ "add_link": { "into": "Office", "category": "x-printers" } }""", "It changes nothing: category 'Printers' of catalog 'Office X' is linked into category 'Office' already.")]
    [InlineData("""{ "remove_link": { "from": "Office", "category": "x-laser" } }""", "It changes nothing: category 'Printers > Laser' of catalog 'Office X' is not linked into category 'Office'.")]
    [InlineData("""{ "add_link": { "into": "Office > Printers", "category": "x-laser" } }""", "'Office > Printers' is linked into catalog 'Virtual V' from another catalog")]
    [InlineData("""{ "add_property": { "property": { "name": "color" } } }""", "'add_property' is not an operation. The operations are add_category, rename_category, move_category, remove_category, add_link and remove_link.")]
    public async Task Apply_AChangeItCannotMake_IsRefused(string changeJson, string expected)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes = new[] { JsonDocument.Parse(changeJson).RootElement } },
            dryRun: true);

        // Assert
        Assert.Equal(McpToolCallOutcome.Failed, result.Outcome);
        Assert.Contains(expected, result.Error);
        Assert.Empty(data.Writes);
    }

    [Fact]
    public async Task Apply_ALinkIntoTheRoot_IsFoundByTheCatalog_AndRemovedOnce()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = LaserX, ListEntryType = nameof(Category), CatalogId = CatalogV });
        await using var harness = CreateHarness(data);

        // Act
        var once = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes = new object[] { new { remove_link = new { category = LaserX } } } },
            dryRun: true);
        var twice = await RunAsync(harness, VirtualBuilder(), Apply,
            new { catalog_id = CatalogV, changes = new object[] { new { remove_link = new { category = LaserX } }, new { remove_link = new { category = LaserX } } } },
            dryRun: true);

        // Assert
        Assert.Equal(["catalog 'Virtual V': link: category 'Printers > Laser' of catalog 'Office X': 1 product -> removed"], GetRows(once.EnsureSucceeded().Json, withFrom: true));
        Assert.Contains("change 2 (remove_link): It changes nothing: category 'Printers > Laser' of catalog 'Office X' is not linked into catalog 'Virtual V'.",
            twice.Error);
    }

    [Fact]
    public async Task Apply_RemovingALinkThisCallAdds_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var changes = new object[]
        {
            new { add_link = new { category = LaserX } },
            new { remove_link = new { category = LaserX } },
        };

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes }, dryRun: true);

        // Assert
        Assert.Contains("category 'Printers > Laser' of catalog 'Office X' is linked into catalog 'Virtual V' by this call: leave it out of add_link instead.",
            result.Error);
    }

    // A link the save does not find as the change names it, such as one saved through the API without its catalog's id, is
    // not answered as removed: the change fails, and nothing is saved.
    [Fact]
    public async Task Apply_ALinkTheSaveDoesNotFind_IsNotAnsweredAsRemoved()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = LaserX, ListEntryType = nameof(Category), CategoryId = OfficeV });
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Apply,
            new { catalog_id = CatalogV, changes = new object[] { new { remove_link = new { from = "Office", category = LaserX } } } }, dryRun: false);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("Failed: change 1 (remove_link category 'Printers > Laser' of catalog 'Office X' out of category 'Office'): change 1 (remove_link " +
            "category 'Printers > Laser' of catalog 'Office X' out of category 'Office'): the link was not found, so it was not removed.", result.Error);
        Assert.Empty(data.Writes);
        Assert.Contains(data.CategoryLinks, x => x.ListEntryId == LaserX && x.CategoryId == OfficeV);
    }

    // A physical catalog is changed with the physical catalog tools, and they take no link.
    [Fact]
    public async Task ThePhysicalAndVirtualTools_EachRefuseTheOtherKindOfCatalog()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var link = new object[] { new { add_link = new { category = LaserX } } };

        // Act
        var onPhysical = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogX, changes = link }, dryRun: true);
        var physicalTool = await RunAsync(harness, VirtualBuilder(), "apply_catalog_changes", new { catalog_id = CatalogX, changes = link }, dryRun: true);

        // Assert
        Assert.Equal("Catalog 'Office X' is a physical catalog: setup_catalog and apply_catalog_changes change it.", onPhysical.Error);
        Assert.Contains("'add_link' is not an operation. The operations are add_category, rename_category, move_category, remove_category, add_property, " +
            "change_property and remove_property.", physicalTool.Error);
    }

    // The links API checks no target; the tool checks catalog:update on the virtual catalog, and the link and delete
    // permissions on what a link brings in, as the links API.
    [Fact]
    public async Task Apply_ChecksTheTargetAndWhatALinkBringsIn()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var updaterOfX = McpTestUser.Create("updater-of-x").WithPermissions(["catalog:access", .. CatalogReadPermissions, "catalog:categories:link"])
            .WithScopedPermission("catalog:update", CatalogScope, CatalogX);
        var withoutLink = McpTestUser.Create("without-link").WithPermissions(["catalog:access", .. CatalogReadPermissions, "catalog:update"]);

        // Act
        var target = await RunAsync(harness, updaterOfX, Apply, new { catalog_id = CatalogV, changes = new object[] { new { add_link = new { category = LaserX } } } },
            dryRun: true);
        var link = await RunAsync(harness, withoutLink, Apply, new { catalog_id = CatalogV, changes = new object[] { new { add_link = new { category = LaserX } } } },
            dryRun: true);
        var unlink = await RunAsync(harness, withoutLink, Apply,
            new { catalog_id = CatalogV, changes = new object[] { new { remove_link = new { from = "Office", category = PrintersX } } } }, dryRun: true);

        // Assert
        Assert.Equal(McpToolCallOutcome.Forbidden, target.Outcome);
        Assert.Equal("Your catalog:update permission does not cover catalog 'catalog-v'.", target.Error);
        Assert.Equal("Your catalog:categories:link permission does not cover the catalog of category 'Printers > Laser' of catalog 'Office X'.", link.Error);
        Assert.Equal("Removing a link needs catalog:categories:delete on what it links, as the links API checks it: your permission does not cover the catalog " +
            "of category 'Printers' of catalog 'Office X'.", unlink.Error);
    }

    // A linked category's product count in the preview is product data: shown with catalog:products:read on the linked
    // category's catalog, left out without it.
    [Fact]
    public async Task Apply_TheProductCountOfALinkedCategory_NeedsProductsRead()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object arguments = new { catalog_id = CatalogV, changes = new object[] { new { add_link = new { category = LaserX } } } };

        // Act
        var without = await RunAsync(harness, LinkerOfX(), Apply, arguments, dryRun: true);
        var with = await RunAsync(harness, LinkerOfX().WithScopedPermission("catalog:products:read", CatalogScope, CatalogX), Apply, arguments, dryRun: true);

        // Assert
        Assert.Equal(["catalog 'Virtual V': link: category 'Printers > Laser' of catalog 'Office X'"], GetRows(without.EnsureSucceeded().Json));
        Assert.Equal(["catalog 'Virtual V': link: category 'Printers > Laser' of catalog 'Office X': 1 product"], GetRows(with.EnsureSucceeded().Json));
    }

    // A user limited to the catalogs X and V gets the answer of an unknown category for one of Y.
    [Fact]
    public async Task Apply_ALinkOfACatalogTheUserMayNotRead_IsAnsweredAsAnUnknownOne()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var user = McpTestUser.Create("of-x-and-v").WithPermissions("catalog:access");
        foreach (var permission in CatalogReadPermissions.Concat(["catalog:update", "catalog:categories:link"]))
        {
            user.WithScopedPermission(permission, CatalogScope, CatalogX, CatalogV);
        }

        // Act
        var ofY = await RunAsync(harness, user, Apply, new { catalog_id = CatalogV, changes = new object[] { new { add_link = new { category = ToolsY } } } }, dryRun: true);
        var unknown = await RunAsync(harness, user, Apply, new { catalog_id = CatalogV, changes = new object[] { new { add_link = new { category = "nope-id" } } } },
            dryRun: true);

        var ofYByCatalogId = await RunAsync(harness, user, Apply,
            new { catalog_id = CatalogV, changes = new object[] { new { add_link = new { category = "Tools", catalog = CatalogY } } } }, dryRun: true);
        var ofYByCatalogName = await RunAsync(harness, user, Apply,
            new { catalog_id = CatalogV, changes = new object[] { new { add_link = new { category = "Tools", catalog = "LEAK-Y Catalog" } } } }, dryRun: true);
        var unknownCatalog = await RunAsync(harness, user, Apply,
            new { catalog_id = CatalogV, changes = new object[] { new { add_link = new { category = "Tools", catalog = "nope-catalog" } } } }, dryRun: true);

        // Assert
        Assert.False(ofY.Succeeded);
        Assert.Equal(unknown.Error, ofY.Error.Replace(ToolsY, "nope-id"));
        Assert.Equal(unknownCatalog.Error, ofYByCatalogId.Error.Replace(CatalogY, "nope-catalog"));
        Assert.Equal(unknownCatalog.Error, ofYByCatalogName.Error.Replace("LEAK-Y Catalog", "nope-catalog"));
    }

    // Products filed in a virtual catalog's own category, which only the API allows, would be deleted with it.
    [Fact]
    public async Task Apply_RemovingAnOwnCategoryWithProductsFiledInIt_IsRefused_AndWithoutThemRemovesIt()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Categories.Add(new Category { Id = "v-deals", Code = "deals", Name = "Deals", CatalogId = CatalogV, IsActive = true });
        var filed = data.GetProduct(OldPrinter).CloneTyped();
        filed.Id = "v-p1";
        filed.Code = "V-100";
        filed.CatalogId = CatalogV;
        filed.CategoryId = OfficeV;
        data.Products.Add(filed);
        await using var harness = CreateHarness(data);

        // Act
        var withProducts = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes = new object[] { new { remove_category = new { category = "Office" } } } },
            dryRun: true);
        var empty = await RunAsync(harness, VirtualBuilder(), Apply, new { catalog_id = CatalogV, changes = new object[] { new { remove_category = new { category = "Deals" } } } },
            dryRun: false);

        // Assert
        Assert.Contains("Products are filed under category 'Office' in the virtual catalog itself, which only the API allows: removing it would delete them.",
            withProducts.Error);
        empty.EnsureSucceeded();
        Assert.DoesNotContain(data.Categories, x => x.Id == "v-deals");
    }

    // Removing an own category removes the links into it, which remove_link removes only with the delete permission on what
    // a link brings in: a builder of V without catalog:categories:delete on the catalogs of the categories linked into
    // Office (X's Printers, Y's Tools), or without catalog:products:delete on X for X-100 linked into Deals, is refused
    // without naming them; with those permissions, or every permission granted globally, it passes.
    [Fact]
    public async Task Apply_RemovingAnOwnCategory_NeedsTheDeletePermissionOfWhatItsLinksBringIn()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Categories.Add(new Category { Id = "v-deals", Code = "deals", Name = "Deals", CatalogId = CatalogV, IsActive = true });
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = LaserPrinter, ListEntryType = nameof(CatalogProduct), CatalogId = CatalogV, CategoryId = "v-deals" });
        await using var harness = CreateHarness(data);
        object office = new { catalog_id = CatalogV, changes = new object[] { new { remove_category = new { category = "Office" } } } };
        object deals = new { catalog_id = CatalogV, changes = new object[] { new { remove_category = new { category = "Deals" } } } };

        // Act
        var categoriesRefused = await RunAsync(harness, BuilderOfV(), Apply, office, dryRun: true);
        var productsRefused = await RunAsync(harness, BuilderOfV(), Apply, deals, dryRun: true);
        var categoriesAllowed = await RunAsync(harness, BuilderOfV().WithScopedPermission("catalog:categories:delete", CatalogScope, CatalogX, CatalogY), Apply,
            office, dryRun: true);
        var productsAllowed = await RunAsync(harness, BuilderOfV().WithScopedPermission("catalog:products:delete", CatalogScope, CatalogX), Apply, deals,
            dryRun: true);
        var globalOffice = await RunAsync(harness, VirtualBuilder(), Apply, office, dryRun: true);
        var globalDeals = await RunAsync(harness, VirtualBuilder(), Apply, deals, dryRun: true);

        // Assert
        Assert.Equal(McpToolCallOutcome.Forbidden, categoriesRefused.Outcome);
        Assert.Equal("Removing category 'Office' also removes the links of categories of other catalogs linked into it, which needs " +
            "catalog:categories:delete on those categories, as remove_link does: your permission does not cover them.", categoriesRefused.Error);
        Assert.Equal("Removing category 'Deals' also removes the links of products of other catalogs linked into it, which needs " +
            "catalog:products:delete on those products, as remove_link does: your permission does not cover them.", productsRefused.Error);
        Assert.DoesNotContain(Marker, categoriesRefused.Error);
        categoriesAllowed.EnsureSucceeded();
        productsAllowed.EnsureSucceeded();
        globalOffice.EnsureSucceeded();
        globalDeals.EnsureSucceeded();
        Assert.Empty(data.Writes);
    }

    // REST refuses any move into a virtual catalog; an own category moves within its virtual catalog through the mover.
    [Fact]
    public async Task Apply_MovesAnOwnCategoryWithinTheVirtualCatalog()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Categories.Add(new Category { Id = "v-deals", Code = "deals", Name = "Deals", CatalogId = CatalogV, IsActive = true });
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, VirtualBuilder(), Apply,
            new { catalog_id = CatalogV, changes = new object[] { new { move_category = new { category = "Office", parent = "Deals" } } } }, dryRun: false);

        // Assert
        result.EnsureSucceeded();
        Assert.Equal(("v-deals", CatalogV), (data.GetCategory(OfficeV).ParentId, data.GetCategory(OfficeV).CatalogId));
    }

    private static Task<McpToolCallResult> RunAsync(McpToolHarness harness, ClaimsPrincipal user, string toolName, object arguments, bool dryRun)
    {
        var json = JsonSerializer.SerializeToElement(arguments);
        var values = json.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
        values["dryRun"] = JsonSerializer.SerializeToElement(dryRun);

        return harness.CallAsync(user, toolName, values, dryRun ? null : new McpToolCallOptions { AsApprovedChange = true }, TestContext.Current.CancellationToken);
    }

    // "field: to", or "field: from -> to".
    private static List<string> GetRows(JsonElement json, bool withFrom = false)
    {
        return json.GetProperty("changes").EnumerateArray().Select(x =>
        {
            var field = x.GetProperty("field").GetString();
            var to = x.TryGetProperty("to", out var value) ? value.GetString() : null;
            var from = x.TryGetProperty("from", out var before) && before.ValueKind == JsonValueKind.String ? before.GetString() : null;

            return withFrom && from != null ? $"{field}: {from} -> {to}" : $"{field}: {to}";
        }).ToList();
    }

    private static List<string> GetWarnings(JsonElement json)
    {
        return json.GetProperty("warnings").EnumerateArray().Select(x => x.GetString()).ToList();
    }
}
