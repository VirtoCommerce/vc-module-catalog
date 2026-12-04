using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Testing;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// A category with more categories under it than one page of the category or link search (500): a listing shows at most
// 500 of them and says so, but a path finds a category wherever it stands among all of them, and the planner of a
// catalog's changes reads all of them. "Aisle 000" to "Aisle 499" come before the category a test looks for, by name and
// by id, as the test services page as the platform's do: categories by name, links by the linked category's id.
[Trait("Category", "Unit")]
public class ManyCategoriesTests
{
    private const int Aisles = 500;

    // A new product's SEO record is a slug, which needs the code pages the platform registers at startup.
    static ManyCategoriesTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // X's Printers after 500 other categories at X's root, the 501st by name: past what a listing reads, found by its path.
    [Fact]
    public async Task SearchProducts_ACategoryPastThe500th_IsFoundByItsPath()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        AddAisles(data, CatalogX, parentId: null, Aisles);
        await using var harness = CreateHarness(data);

        // Act
        var result = await CallAsync(harness, GlobalManager(), "search_products", new { store_id = StoreX, category = "Printers > Laser" });

        // Assert
        Assert.Equal(["X-100"], GetSkus(result.EnsureSucceeded().Json));
        AssertPaged(data, "categories");
    }

    // Two categories named Printers at X's root, the 500th and the 501st by name: the path is refused with both ids.
    [Fact]
    public async Task SearchProducts_ANameTwoCategoriesShareAcrossThe500th_IsRefusedWithBothIds()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        AddAisles(data, CatalogX, parentId: null, Aisles - 1);
        data.Categories.Add(new Category { Id = "x-printers-2", Code = "printers-2", Name = "Printers", CatalogId = CatalogX, IsActive = true });
        await using var harness = CreateHarness(data);

        // Act
        var result = await CallAsync(harness, GlobalManager(), "search_products", new { store_id = StoreX, category = "Printers" });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("'Printers' names 2 categories: give the id of one of x-printers, x-printers-2.", result.Error);
    }

    // Zinc linked into V's Office after 502 other linked categories, the last by id and by name: found by its path.
    [Fact]
    public async Task SearchProducts_ALinkedCategoryPastThe500th_IsFoundByItsPath()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        LinkAislesAndZincIntoOffice(data);
        await using var harness = CreateHarness(data);

        // Act
        var result = await CallAsync(harness, GlobalManager(), "search_products", new { store_id = StoreV, category = "Office > Zinc" });

        // Assert
        Assert.Equal(["X-900"], GetSkus(result.EnsureSucceeded().Json));
        AssertPaged(data, "links");
    }

    // V's own category Deals with 500 subcategories of its own and X's Laser linked into it, the 501st by name: a new
    // product's row into Deals goes into Laser, the one category linked in.
    [Fact]
    public async Task SaveProducts_AnOwnCategoryWith500Subcategories_TakesTheCategoryLinkedIntoIt()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Categories.Add(new Category { Id = "v-deals", Code = "deals", Name = "Deals", CatalogId = CatalogV, IsActive = true });
        AddAisles(data, CatalogV, "v-deals", Aisles);
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = LaserX, ListEntryType = nameof(Category), CatalogId = CatalogV, CategoryId = "v-deals" });
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "NEW-V", name = "Desk lamp", category = "Deals" }];

        // Act
        var result = await CallAsync(harness, ProductManager(), "save_products", new { store_id = StoreV, expected_count = 1, products = rows, dryRun = true });

        // Assert
        var changes = result.EnsureSucceeded().Json.GetProperty("rows")[0].GetProperty("changes").EnumerateArray();
        Assert.Contains(changes, x => x.GetProperty("field").GetString() == "category" && x.GetProperty("to").GetString() == "Deals > Laser");
    }

    // The planner reads every category linked into V's Office: Zinc, the last by id, takes its name there.
    [Fact]
    public async Task ApplyVirtualCatalogChanges_TheNameOfALinkedCategoryPastThe500th_IsTaken()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        LinkAislesAndZincIntoOffice(data);
        await using var harness = CreateHarness(data);
        object[] changes = [new { add_category = new { parent = "Office", name = "Zinc" } }];

        // Act
        var result = await CallAsync(harness, VirtualBuilder(), "apply_virtual_catalog_changes", new { catalog_id = CatalogV, changes, dryRun = true });

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains("category 'Office' already has a category named 'Zinc'.", result.Error);
        AssertPaged(data, "links");
    }

    private static ClaimsPrincipal ProductManager()
    {
        return McpTestUser.Create("product-manager").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update",
            "catalog:products:create"]);
    }

    private static ClaimsPrincipal VirtualBuilder()
    {
        return McpTestUser.Create("virtual-builder").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:create",
            "catalog:update", "catalog:delete", "catalog:categories:create", "catalog:categories:link", "catalog:products:link"]);
    }

    // "Aisle 000" and on under the parent, or at the catalog's root, with ids that sort as their names do.
    private static List<Category> AddAisles(CatalogToolsTestData data, string catalogId, string parentId, int count)
    {
        var aisles = Enumerable.Range(0, count)
            .Select(x => new Category
            {
                Id = $"{parentId ?? catalogId}-aisle-{x:000}", Code = $"aisle-{x:000}", Name = $"Aisle {x:000}", CatalogId = catalogId, ParentId = parentId,
                IsActive = true,
            })
            .ToList();
        data.Categories.AddRange(aisles);

        return aisles;
    }

    // 500 aisles of X and then Zinc, with the product X-900, under X's Shelf, each linked into V's Office: with Printers and
    // Tools, 503 categories are linked into Office, Zinc the last by id and by name.
    private static void LinkAislesAndZincIntoOffice(CatalogToolsTestData data)
    {
        data.Categories.Add(new Category { Id = "x-shelf", Code = "shelf", Name = "Shelf", CatalogId = CatalogX, IsActive = true });
        var zinc = new Category { Id = "x-zinc", Code = "zinc", Name = "Zinc", CatalogId = CatalogX, ParentId = "x-shelf", IsActive = true };
        data.Categories.Add(zinc);

        foreach (var category in AddAisles(data, CatalogX, "x-shelf", Aisles).Append(zinc))
        {
            data.CategoryLinks.Add(new CategoryLink { ListEntryId = category.Id, ListEntryType = nameof(Category), CatalogId = CatalogV, CategoryId = OfficeV });
        }

        data.Products.Add(new CatalogProduct
        {
            Id = "x-p9", Code = "X-900", Name = "Zinc plate", CatalogId = CatalogX, CategoryId = zinc.Id, IsActive = true, IsBuyable = true,
            StartDate = Saved.AddDays(-30), ModifiedDate = Saved, Properties = [],
        });
    }

    // The searches of the kind went past their first page, and none read more than a listing does.
    private static void AssertPaged(CatalogToolsTestData data, string kind)
    {
        var takes = data.Searches.Where(x => x.StartsWith($"{kind} ", StringComparison.Ordinal)).Select(x => int.Parse(x[(x.IndexOf('+') + 1)..])).ToList();

        Assert.Contains($"{kind} {CatalogTree.PageSize}+{CatalogTree.PageSize}", data.Searches);
        Assert.All(takes, x => Assert.True(x <= CatalogTree.MaxChildrenPerCategory + 1, $"Take {x}"));
    }

    private static List<string> GetSkus(JsonElement json)
    {
        return json.GetProperty("products").GetProperty("items").EnumerateArray().Select(x => x.GetProperty("sku").GetString()).ToList();
    }
}
