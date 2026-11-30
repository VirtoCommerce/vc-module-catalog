using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Jobs;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.CatalogModule.MCP.Tools;
using VirtoCommerce.CatalogModule.Tests.MCP.ProductSetup;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.MCP.Testing;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// delete_products, take_products_off_sale and put_products_on_sale over the test data: the store X sells the catalog X
// (X-100 in Laser, active; X-200 in Printers, inactive); the store V sells the virtual catalog V, whose own category
// Office links X's Printers and Y's Tools. The dry run plans, the approved run queues the job, and the tests run the job's
// handler themselves.
[Trait("Category", "Unit")]
public class ProductActionToolsTests
{
    private const string Delete = ProductActionTools.DeleteToolName;
    private const string TakeOffSale = ProductActionTools.TakeOffSaleToolName;
    private const string PutOnSale = ProductActionTools.PutOnSaleToolName;

    private static readonly string[] Tools = [Delete, PutOnSale, TakeOffSale];

    // The role's catalog permissions, granted globally: catalog:update and catalog:delete, which the products API's
    // catalog:products:update and catalog:products:delete fall back to.
    private static ClaimsPrincipal ProductManager()
    {
        return McpTestUser.Create("product-manager").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update", "catalog:delete"]);
    }

    [Fact]
    public async Task Tools_AreSeenWithTheirPermissions()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var editor = McpTestUser.Create("editor").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update"]);

        // Act
        var manager = harness.GetVisibleToolNames(ProductManager()).Where(Tools.Contains);
        var edits = harness.GetVisibleToolNames(editor).Where(Tools.Contains);
        var reader = harness.GetVisibleToolNames(ManagerOf(CatalogX)).Where(Tools.Contains);

        // Assert
        Assert.Equal(Tools, manager.Order());
        Assert.Equal([PutOnSale, TakeOffSale], edits.Order());
        Assert.Empty(reader);
    }

    // The list guards the products, and a mode is needed to take them off sale: each is checked before anything is read.
    [Theory]
    [InlineData(Delete, "no names", "skus is empty: name the products, each by its SKU, and their number as expected_count.")]
    [InlineData(Delete, "no count", "expected_count is required: the number of products the call names, so products lost on the way are found.")]
    [InlineData(PutOnSale, "wrong count", "expected 3 products, received 2: products were lost on the way. Send the call again.")]
    [InlineData(TakeOffSale, "no mode", "mode is required: hidden (inactive: the storefront does not list the products) or not_buyable (listed, but not buyable).")]
    [InlineData(TakeOffSale, "unknown mode", "mode 'gone' is not known: hidden (inactive: the storefront does not list the products) or not_buyable")]
    public async Task Tools_TheArgumentsOfTheCall_AreCheckedFirst(string tool, string kind, string error)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var arguments = new Dictionary<string, object> { ["store_id"] = StoreX, ["dryRun"] = true };

        if (tool == TakeOffSale && kind != "no mode")
        {
            arguments["mode"] = kind == "unknown mode" ? "Gone" : "hidden";
        }

        if (kind != "no names")
        {
            arguments["skus"] = new[] { "X-100", "X-200" };
        }

        if (kind != "no count")
        {
            arguments["expected_count"] = kind == "wrong count" ? 3 : 2;
        }

        // Act
        var result = await CallAsync(harness, ProductManager(), tool, arguments);

        // Assert
        Assert.Contains(error, result.Error);
        Assert.Empty(data.Writes);
        Assert.Empty(data.Jobs.Jobs);
    }

    [Fact]
    public async Task Tools_MoreProductsThanACallTakes_AreRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var skus = Enumerable.Range(1, ProductActionTools.MaxProducts + 1).Select(x => $"N-{x}").ToArray();

        // Act
        var result = await RunAsync(harness, ProductManager(), Delete, skus);

        // Assert
        Assert.Contains("5,001 products were named; a call takes at most 5,000. Send them in several calls.", result.Error);
    }

    [Fact]
    public async Task TheDescriptions_NameTheLimitOfACall()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var limit = $"At most {ProductActionTools.MaxProducts.ToString("N0", CultureInfo.InvariantCulture)} a call.";

        // Act
        var descriptions = Tools.Select(x => harness.GetTool(x).ProtocolTool.Description).ToList();

        // Assert
        Assert.All(descriptions, x => Assert.Contains(limit, x));
    }

    // The dry run plans the flag of each product, counts the ones that are so already and refuses an unknown name and a
    // product named twice (by SKU, then by id); nothing is saved or queued.
    [Fact]
    public async Task TakeOffSale_DryRun_PlansTheFlag_AndChangesNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "X-200", "NOPE-1", LaserPrinter, " "], mode: "hidden");

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("Hides 1 product: the storefront does not list them. Unchanged: 1 product. Refused: 3 products.", GetText(json, "summary"));
        Assert.Equal((5, 1, 1, 3), (Count(json, "product_count"), Count(json, "change_count"), Count(json, "unchanged_count"), Count(json, "refused_count")));
        Assert.False(json.TryGetProperty("delete_count", out _));
        var row = Assert.Single(json.GetProperty("products").EnumerateArray());
        Assert.Equal((1, "X-100", "Laser printer"), (row.GetProperty("row").GetInt32(), GetText(row, "sku"), GetText(row, "name")));
        Assert.Equal(["active: true -> false"], GetChanges(row));
        var refused = json.GetProperty("refused").EnumerateArray().ToDictionary(x => x.GetProperty("row").GetInt32(), x => GetText(x, "reason"));
        Assert.Equal("SKU 'NOPE-1' is not among the products you may work on in store 'store-x'. search_products finds products by name.", refused[3]);
        Assert.Equal("It names the same product as row 1: a call changes a product once.", refused[4]);
        Assert.Equal("An empty name: name each product by its SKU, or by its id.", refused[5]);
        Assert.Equal("The products are sold by Store V, Store X.", GetText(json, "sold_by"));
        Assert.Contains("get_job_status", GetText(json, "next_step"));
        Assert.Empty(data.Writes);
        Assert.Empty(data.Jobs.Jobs);
        Assert.True(data.GetProduct(LaserPrinter).IsActive);
    }

    [Fact]
    public async Task TakeOffSale_NotBuyable_LeavesTheProductListed()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100"], mode: "Not_Buyable");

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("Makes 1 product not buyable: the storefront lists them.", GetText(json, "summary"));
        Assert.Equal(["buyable: true -> false"], GetChanges(json.GetProperty("products")[0]));
    }

    // A call that changes nothing is refused, with the reason of every refused product.
    [Theory]
    [InlineData(new[] { "X-200" }, "Nothing to change: the products are so already.")]
    [InlineData(new[] { "X-200", "NOPE-1" }, "Nothing to change: 1 product refused, the others are so already. Row 2 (NOPE-1): SKU 'NOPE-1' is not among")]
    [InlineData(new[] { "NOPE-1" }, "Nothing to change: 1 product refused. Row 1 (NOPE-1): SKU 'NOPE-1' is not among")]
    public async Task Tools_ACallThatChangesNothing_IsRefused(string[] skus, string error)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, skus, mode: "hidden");

        // Assert
        Assert.Contains(error, result.Error);
        Assert.Empty(data.Jobs.Jobs);
    }

    // A product's variations keep their own state: the answer names the products whose variations the call does not name.
    [Fact]
    public async Task TakeOffSale_AProductWithVariations_SaysTheyKeepTheirState()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(Product("x-v1", "X-100-A", LaserX, mainProductId: LaserPrinter));
        data.Products.Add(Product("x-v2", "X-100-B", LaserX, mainProductId: LaserPrinter));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "X-100-B"], mode: "hidden");

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Contains("Products with variations the call does not name: X-100 (1 variation). Each variation keeps its own state, so customers can " +
            "still buy them: name their SKUs too (get_product lists them).", GetTexts(json, "warnings"));
        Assert.Equal(1, Count(json.GetProperty("products")[0], "variation_count"));
    }

    [Fact]
    public async Task PutOnSale_DryRun_MakesTheProductActiveAndBuyable()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.GetProduct(OldPrinter).IsBuyable = false;
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), PutOnSale, ["X-200", "X-100"]);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("Puts 1 product on sale. Unchanged: 1 product.", GetText(json, "summary"));
        Assert.Equal(["active: false -> true", "buyable: false -> true"], GetChanges(json.GetProperty("products")[0]));
    }

    // The check runs on the product as the plan leaves it: what else keeps it from being bought refuses it, named, also when
    // the product is on sale already.
    [Fact]
    public async Task PutOnSale_AProductSomethingElseKeepsFromSale_IsRefusedWithTheReasons()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.NotIndexed.Add(OldPrinter);
        data.GetCategory(LaserX).IsActive = false;
        data.Products.Add(Product("x-p3", "X-300", PrintersX, isActive: false));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), PutOnSale, ["X-200", "X-100", "X-300"]);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("Puts 1 product on sale. Refused: 2 products.", GetText(json, "summary"));
        var refused = json.GetProperty("refused").EnumerateArray().ToDictionary(x => GetText(x, "sku"), x => GetText(x, "reason"));
        Assert.Equal("Something else keeps it from being bought: The product is not in the search index. get_product shows how to fix it.", refused["X-200"]);
        Assert.Equal("Something else keeps it from being bought: A category above the product is not active. get_product shows how to fix it.", refused["X-100"]);
    }

    // Another part's finding is named to a user who may read the part and counted for one who may not; the approved run only
    // counts it, as its answer is kept for the requester.
    [Fact]
    public async Task PutOnSale_AnotherPartsFinding_IsNamedOnlyToAReaderOfThePart()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data, x => x.AddSingleton<IProductSetupPart>(
            new TestProductCheckPart("price", "price-missing") { Permissions = new() { Read = "pricing:read" } }));
        var reader = McpTestUser.Create("pricing-reader").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update", "pricing:read"]);

        // Act
        var named = await RunAsync(harness, reader, PutOnSale, ["X-200"]);
        var counted = await RunAsync(harness, ProductManager(), PutOnSale, ["X-200"]);
        var approved = await RunAsync(harness, reader, PutOnSale, ["X-200"], dryRun: false);

        // Assert
        Assert.Contains("Row 1 (X-200): Something else keeps it from being bought: price-missing of X-200. get_product shows how to fix it.", named.Error);
        Assert.Contains("Row 1 (X-200): Something else keeps it from being bought: Test part price: 1 finding keeps it from being bought (needs " +
            "pricing:read). get_product shows how to fix it.", counted.Error);
        Assert.Contains("Row 1 (X-200): Something else keeps it from being bought: Test part price: 1 finding keeps it from being bought. get_product", approved.Error);
    }

    [Fact]
    public async Task DeleteProducts_DryRun_CountsTheProductsAndTheirVariations()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(Product("x-v1", "X-100-A", LaserX, mainProductId: LaserPrinter));
        data.Products.Add(Product("x-v2", "X-100-B", LaserX, mainProductId: LaserPrinter));
        await using var harness = CreateHarness(data);

        // Act
        var all = await RunAsync(harness, ProductManager(), Delete, ["X-100", "X-200"]);
        var named = await RunAsync(harness, ProductManager(), Delete, ["X-100", "X-100-B"]);

        // Assert
        var json = all.EnsureSucceeded().Json;
        Assert.Equal("Deletes 2 products and their 2 variations.", GetText(json, "summary"));
        Assert.Equal((2, 2, 2), (Count(json, "product_count"), Count(json, "delete_count"), Count(json, "variation_count")));
        Assert.False(json.TryGetProperty("change_count", out _));
        var first = json.GetProperty("products")[0];
        Assert.Equal(("X-100", "Laser printer", 2), (GetText(first, "sku"), GetText(first, "name"), Count(first, "variation_count")));
        Assert.False(first.TryGetProperty("changes", out _));
        Assert.Contains("Deleting cannot be undone: the products go with their variations, prices and stock.", GetTexts(json, "warnings"));
        // A variation the call names is counted as a product, not again as a variation.
        Assert.Equal("Deletes 2 products and their 1 variation.", GetText(named.EnsureSucceeded().Json, "summary"));
        Assert.Empty(data.Writes);
    }

    // The products API's delete permission on the product's own catalog: catalog:delete limited to another catalog does not
    // cover it, in the dry run and in the job.
    [Fact]
    public async Task DeleteProducts_WithoutTheDeletePermissionOfTheCatalog_IsRefused()
    {
        // Arrange
        var user = McpTestUser.Create("deleter-of-y").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions])
            .WithScopedPermission("catalog:delete", CatalogScope, CatalogY);
        var data = new CatalogToolsTestData { JobUser = user };
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, user, Delete, ["X-100"]);
        var job = await RunJobAsync(data, ProductActions.Delete, ["X-100"]);

        // Assert
        Assert.Contains("Nothing to change: 1 product refused. Row 1 (X-100): Your catalog:products:delete permission does not cover the catalog of SKU 'X-100'.",
            result.Error);
        Assert.Equal("The user who runs the change has no catalog:products:delete permission for the catalog of SKU 'X-100'.",
            GetText(job.Result.GetProperty("refused")[0], "reason"));
        Assert.Empty(data.Writes);
    }

    // A product of a catalog the user may not read is not found, by its SKU or its id, with the words of an unknown SKU.
    [Fact]
    public async Task Tools_AProductOfACatalogTheUserMayNotRead_IsNotFound()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await RunAsync(harness, BuilderOf(CatalogX), TakeOffSale, ["X-100", "LEAK-Y-100", Drill], mode: "hidden", storeId: StoreV);

        // Assert
        var json = result.EnsureSucceeded().Json;
        var refused = json.GetProperty("refused").EnumerateArray().Select(x => GetText(x, "reason")).ToList();
        Assert.Equal("SKU 'LEAK-Y-100' is not among the products you may work on in store 'store-v'. search_products finds products by name.", refused[0]);
        Assert.Equal(refused[0].Replace("LEAK-Y-100", Drill), refused[1]);
        Assert.Equal("The products are sold by Store V, Store X.", GetText(json, "sold_by"));
        Assert.DoesNotContain(Marker, json.GetRawText().Replace("LEAK-Y-100", string.Empty).Replace(Drill, string.Empty));
    }

    // A SKU two catalogs of the store hold is refused: the dry run names the products' ids, the approved run no catalog; an
    // id names one product.
    [Fact]
    public async Task Tools_ASkuTwoCatalogsHold_IsRefused_AndAnIdNamesOneProduct()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(Product("LEAK-Y-p2", "X-100", ToolsY, catalogId: CatalogY));
        await using var harness = CreateHarness(data);

        // Act
        var dryRun = await RunAsync(harness, ProductManager(), PutOnSale, ["X-100", "X-200"], storeId: StoreV);
        var byId = await RunAsync(harness, ProductManager(), TakeOffSale, [LaserPrinter], mode: "hidden", storeId: StoreV);
        await RunAsync(harness, ProductManager(), PutOnSale, ["X-100", "X-200"], storeId: StoreV, dryRun: false);

        // Assert
        Assert.Equal("SKU 'X-100' is in 2 catalogs of the store: 'Office X' (product id x-p1), 'LEAK-Y Catalog' (product id LEAK-Y-p2). Name the product " +
            "by its id.", GetText(dryRun.EnsureSucceeded().Json.GetProperty("refused")[0], "reason"));
        Assert.Equal("X-100", GetText(byId.EnsureSucceeded().Json.GetProperty("products")[0], "sku"));
        var approved = Assert.IsType<ProductActionPreview>(Assert.Single(data.Jobs.Jobs).Request.Preview);
        Assert.Equal("SKU 'X-100' is in two catalogs of the store: name the product by its id.", approved.Refused[0].Reason);
    }

    // The approved run plans the products again and queues the job; nothing changes before the job runs.
    [Theory]
    [InlineData(Delete, ProductActions.Delete, null, "Delete 1 product of store 'Store X'")]
    [InlineData(TakeOffSale, ProductActions.TakeOffSale, ProductActions.Hidden, "Hide 1 product of store 'Store X'")]
    [InlineData(TakeOffSale, ProductActions.TakeOffSale, ProductActions.NotBuyable, "Make 1 product of store 'Store X' not buyable")]
    [InlineData(PutOnSale, ProductActions.PutOnSale, null, "Put 1 product of store 'Store X' on sale")]
    public async Task Tools_Approved_QueueTheJob(string tool, string action, string mode, string title)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        var sku = tool == PutOnSale ? "X-200" : "X-100";

        // Act
        var result = await RunAsync(harness, ProductManager(), tool, [sku], mode, dryRun: false);

        // Assert
        Assert.Equal(title, GetText(result.EnsureSucceeded().Json, "title"));
        var (handler, payload, request) = Assert.Single(data.Jobs.Jobs);
        Assert.Equal(typeof(ProductActionJob), handler);
        var jobPayload = Assert.IsType<ProductActionJobPayload>(payload);
        Assert.Equal((StoreX, action, mode), (jobPayload.StoreId, jobPayload.Action, jobPayload.Mode));
        Assert.Equal([sku], jobPayload.Skus);
        Assert.Equal(1, request.TotalCount);
        // The approved run's answer is kept for the requester: it counts the stores (X, and V through its links) and names none.
        Assert.Equal("The products are sold by 2 stores.", Assert.IsType<ProductActionPreview>(request.Preview).SoldBy);
        Assert.Empty(data.Writes);
    }

    [Fact]
    public async Task Job_TakesProductsOffSale_AndRecordsWhatItDid()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };

        // Act
        var context = await RunJobAsync(data, ProductActions.TakeOffSale, ["X-100", "X-200", "NOPE-1"], ProductActions.Hidden);

        // Assert
        Assert.False(data.GetProduct(LaserPrinter).IsActive);
        // The product is saved as read whole: its images stay.
        Assert.Single(data.GetProduct(LaserPrinter).Images);
        Assert.Equal(["save products X-100"], data.Writes);
        var result = context.Result;
        Assert.Equal((3, 1, 1, 1, 0), (Count(result, "product_count"), Count(result, "changed_count"), Count(result, "unchanged_count"),
            Count(result, "refused_count"), Count(result, "failed_count")));
        Assert.False(result.TryGetProperty("deleted_count", out _));
        var refused = Assert.Single(result.GetProperty("refused").EnumerateArray());
        Assert.Equal((3, "NOPE-1"), (refused.GetProperty("row").GetInt32(), GetText(refused, "sku")));
        Assert.Equal("3 of 3 products: 1 changed, 1 unchanged, 1 refused, 0 failed.", Assert.Single(context.Reports).Message);
        Assert.Equal("The storefront shows it after the search index updates, usually within a minute.", GetText(result, "storefront"));
    }

    // Each batch is checked on the data of its moment: a product something else keeps from sale is refused and named.
    [Fact]
    public async Task Job_PutsProductsOnSale_AndRefusesTheOnesThatCannotBeSold()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Products.Add(Product("x-p3", "X-300", PrintersX, isActive: false));
        data.NotIndexed.Add("x-p3");

        // Act
        var context = await RunJobAsync(data, ProductActions.PutOnSale, ["X-200", "X-300"]);

        // Assert
        Assert.True(data.GetProduct(OldPrinter).IsActive);
        Assert.False(data.GetProduct("x-p3").IsActive);
        Assert.Equal((1, 1), (Count(context.Result, "changed_count"), Count(context.Result, "refused_count")));
        Assert.Equal("Something else keeps it from being bought: The product is not in the search index. get_product shows how to fix it.",
            GetText(context.Result.GetProperty("refused")[0], "reason"));
    }

    // The variations are named in the deletion, so their prices, stock and search index documents go too.
    [Fact]
    public async Task Job_DeletesTheProducts_NamingTheirVariations()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Products.Add(Product("x-v1", "X-100-A", LaserX, mainProductId: LaserPrinter));
        data.Products.Add(Product("x-v2", "X-100-B", LaserX, mainProductId: LaserPrinter));

        // Act
        var context = await RunJobAsync(data, ProductActions.Delete, ["X-100", "X-200"]);

        // Assert
        Assert.Equal(["delete products X-100, X-200, X-100-A, X-100-B"], data.Writes);
        Assert.DoesNotContain(data.Products, x => x.CatalogId == CatalogX);
        Assert.Equal((2, 2, 0), (Count(context.Result, "deleted_count"), Count(context.Result, "variations_deleted_count"), Count(context.Result, "refused_count")));
        Assert.False(context.Result.TryGetProperty("changed_count", out _));
        Assert.Equal("2 of 2 products: 2 deleted with 2 variations, 0 refused, 0 failed.", Assert.Single(context.Reports).Message);
    }

    // A variation named after its product, in a later batch, is deleted first: it is counted once and never refused.
    [Fact]
    public async Task Job_AVariationNamedWithItsProduct_IsDeletedOnce()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Products.Add(Product("x-v1", "X-100-A", LaserX, mainProductId: LaserPrinter));
        var others = Enumerable.Range(1, ProductActionJob.BatchSize).Select(x => Product($"n-{x}", $"N-{x}", PrintersX)).ToList();
        data.Products.AddRange(others);
        string[] skus = ["X-100", .. others.Select(x => x.Code), "X-100-A"];

        // Act
        var context = await RunJobAsync(data, ProductActions.Delete, skus);

        // Assert
        Assert.Equal((skus.Length, 0, 0), (Count(context.Result, "deleted_count"), Count(context.Result, "variations_deleted_count"), Count(context.Result, "refused_count")));
    }

    [Fact]
    public async Task Job_ReadsTheProductsOfTheApprovedChange()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.PendingChanges.Add(new McpPendingChange
        {
            Id = "change-1",
            Arguments = JsonSerializer.Serialize(new { store_id = StoreX, mode = "hidden", skus = new[] { "X-100" }, expected_count = 1 }),
        });
        var payload = new ProductActionJobPayload
        {
            PendingChangeId = "change-1",
            StoreId = StoreX,
            UserId = JobUserId,
            Action = ProductActions.TakeOffSale,
            Mode = ProductActions.Hidden,
        };

        // Act
        var context = await RunJobAsync(data, payload);

        // Assert
        Assert.False(data.GetProduct(LaserPrinter).IsActive);
        Assert.Equal(1, Count(context.Result, "changed_count"));
    }

    // A batch that fails counts its products as failed, and the ones it refused once; the next batch goes on.
    [Fact]
    public async Task Job_ABatchThatFails_CountsItsProductsAsFailed_AndTheNextGoesOn()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        var products = Enumerable.Range(1, ProductActionJob.BatchSize + 1).Select(x => Product($"n-{x}", $"N-{x}", PrintersX, isActive: false)).ToList();
        data.Products.AddRange(products);
        data.FailingSaves.Add("N-5");
        data.NotIndexed.Add("n-7");

        // Act
        var context = await RunJobAsync(data, ProductActions.PutOnSale, products.Select(x => x.Code).ToArray());

        // Assert
        var result = context.Result;
        Assert.Equal((ProductActionJob.BatchSize - 1, 1, 1), (Count(result, "failed_count"), Count(result, "refused_count"), Count(result, "changed_count")));
        Assert.Equal("Its batch failed; send the same call again to finish the job.", GetText(result.GetProperty("failed")[0], "reason"));
        Assert.Equal("N-7", GetText(result.GetProperty("refused")[0], "sku"));
        Assert.True(data.GetProduct($"n-{ProductActionJob.BatchSize + 1}").IsActive);
        Assert.Equal(2, context.Reports.Count);
    }

    // The same call again finishes what a job left: a product changed already is unchanged, one deleted is not found.
    [Fact]
    public async Task Job_TheSameCallAgain_FinishesTheJob()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        await RunJobAsync(data, ProductActions.TakeOffSale, ["X-100"], ProductActions.NotBuyable);
        await RunJobAsync(data, ProductActions.Delete, ["X-200"]);

        // Act
        var offSale = await RunJobAsync(data, ProductActions.TakeOffSale, ["X-100"], ProductActions.NotBuyable);
        var deleted = await RunJobAsync(data, ProductActions.Delete, ["X-200"]);

        // Assert
        Assert.Equal((0, 1), (Count(offSale.Result, "changed_count"), Count(offSale.Result, "unchanged_count")));
        Assert.Equal("SKU 'X-200' is not among the products you may work on in store 'store-x'. search_products finds products by name. A product " +
            "that is deleted already is not found either.", GetText(deleted.Result.GetProperty("refused")[0], "reason"));
    }

    [Fact]
    public async Task Job_AUserWhoIsGone_FailsTheJob()
    {
        // Arrange
        var data = new CatalogToolsTestData();

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RunJobAsync(data, ProductActions.Delete, ["X-100"]));

        // Assert
        Assert.Equal("The user the change runs as no longer exists or is locked out.", exception.Message);
        Assert.Empty(data.Writes);
    }

    // A finding put_products_on_sale fixes names it, only when Catalog's part found it.
    [Fact]
    public async Task GetProduct_AProductThatIsNotActiveOrNotBuyable_NamesTheToolThatPutsItOnSale()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.GetProduct(LaserPrinter).IsBuyable = false;
        await using var harness = CreateHarness(data, x => x.AddSingleton<IProductSetupPart>(
            new TestProductCheckPart("price", CatalogProductSetupPart.FindingIds.Inactive) { Permissions = new() { Read = "catalog:read" } }));

        // Act
        var inactive = await CallAsync(harness, GlobalManager(), "get_product", new { store_id = StoreX, sku = "X-200" });
        var notBuyable = await CallAsync(harness, GlobalManager(), "get_product", new { store_id = StoreX, sku = "X-100" });

        // Assert
        var findings = inactive.EnsureSucceeded().Json.GetProperty("findings").EnumerateArray()
            .Where(x => GetText(x, "id") == CatalogProductSetupPart.FindingIds.Inactive)
            .ToDictionary(x => GetText(x, "category"), x => GetText(x, "fix"));
        Assert.Contains("Tool: put_products_on_sale.", findings[CatalogProductSetupPart.PartName]);
        Assert.DoesNotContain("Tool:", findings["price"]);
        var notBuyableFix = notBuyable.EnsureSucceeded().Json.GetProperty("findings").EnumerateArray()
            .Single(x => GetText(x, "id") == CatalogProductSetupPart.FindingIds.NotBuyable);
        Assert.Contains("Tool: put_products_on_sale.", GetText(notBuyableFix, "fix"));
    }

    // Products of two catalogs that one store sells from: each store is named or counted once.
    [Fact]
    public async Task Tools_ProductsOfSeveralCatalogs_CountEachStoreOnce()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var dryRun = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "LEAK-Y-100"], mode: "hidden", storeId: StoreV);
        await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "LEAK-Y-100"], mode: "hidden", storeId: StoreV, dryRun: false);

        // Assert
        Assert.Equal("The products are sold by Store V, Store X, Store Y.", GetText(dryRun.EnsureSucceeded().Json, "sold_by"));
        Assert.Equal("The products are sold by 3 stores.", Assert.IsType<ProductActionPreview>(Assert.Single(data.Jobs.Jobs).Request.Preview).SoldBy);
    }

    // The plan reads each product again: one deleted since the call found it is refused.
    [Fact]
    public async Task Planner_AProductDeletedSinceItWasFound_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var services = new ServiceCollection();
        AddToolServices(services, data);
        await using var provider = services.BuildServiceProvider();
        var planner = provider.GetRequiredService<ProductActionPlanner>();
        var view = await provider.GetRequiredService<CatalogAccess>().GetStoreViewAsync(ProductManager(), StoreX);
        var rows = await planner.ResolveAsync(ProductManager(), view, ProductActions.Delete, ["X-100", "X-200"], isApprovedRun: true);
        data.Products.RemoveAll(x => x.Id == LaserPrinter);

        // Act
        await planner.PlanAsync(ProductManager(), view, ProductActions.Delete, mode: null, rows, isApprovedRun: true);

        // Assert
        Assert.Equal(["It no longer exists: it was deleted since it was found."], rows[0].GetErrors());
        Assert.False(rows[1].IsRefused);
    }

    private static Task<McpToolCallResult> RunAsync(McpToolHarness harness, ClaimsPrincipal user, string tool, string[] skus, string mode = null,
        string storeId = StoreX, bool dryRun = true)
    {
        var arguments = new Dictionary<string, object> { ["store_id"] = storeId, ["skus"] = skus, ["expected_count"] = skus.Length, ["dryRun"] = dryRun };

        if (mode != null)
        {
            arguments["mode"] = mode;
        }

        return dryRun
            ? CallAsync(harness, user, tool, arguments)
            : harness.CallAsync(user, tool, arguments, new McpToolCallOptions { AsApprovedChange = true }, TestContext.Current.CancellationToken);
    }

    private static Task<TestJobContext> RunJobAsync(CatalogToolsTestData data, string action, string[] skus, string mode = null)
    {
        return RunJobAsync(data, new ProductActionJobPayload { StoreId = StoreX, UserId = JobUserId, Action = action, Mode = mode, Skus = skus });
    }

    private static async Task<TestJobContext> RunJobAsync(CatalogToolsTestData data, ProductActionJobPayload payload)
    {
        var context = new TestJobContext();
        await CreateJob<ProductActionJob>(data).Execute(payload, context, TestContext.Current.CancellationToken);

        return context;
    }

    private static CatalogProduct Product(string id, string sku, string categoryId, string catalogId = CatalogX, bool isActive = true, string mainProductId = null)
    {
        return new CatalogProduct
        {
            Id = id,
            Code = sku,
            Name = $"Product {sku}",
            CatalogId = catalogId,
            CategoryId = categoryId,
            MainProductId = mainProductId,
            IsActive = isActive,
            IsBuyable = true,
            StartDate = Saved.AddDays(-30),
            ModifiedDate = Saved,
            Images = [],
            Reviews = [],
            Properties = [],
        };
    }

    private static List<string> GetChanges(JsonElement row)
    {
        return row.GetProperty("changes").EnumerateArray()
            .Select(x => $"{GetText(x, "field")}: {GetValue(x, "from")} -> {GetValue(x, "to")}")
            .ToList();
    }

    private static string GetValue(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) ? (value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()) : string.Empty;
    }

    private static List<string> GetTexts(JsonElement element, string name)
    {
        return element.GetProperty(name).EnumerateArray().Select(x => x.GetString()).ToList();
    }

    private static string GetText(JsonElement element, string name)
    {
        return element.GetProperty(name).GetString();
    }

    private static int Count(JsonElement element, string name)
    {
        return element.GetProperty(name).GetInt32();
    }
}
