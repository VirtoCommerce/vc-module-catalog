using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using FluentValidation;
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

    // SKUs the calls send: one of X, one of Y, and both.
    private static readonly string[] SkuOfX = ["X-100"];
    private static readonly string[] SkuOfY = ["LEAK-Y-100"];
    private static readonly string[] SkusOfXAndY = ["X-100", "LEAK-Y-100"];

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

    // The list guards the products, and a mode is needed to take them off sale: each is checked before any product is read.
    [Theory]
    [InlineData(Delete, "no names", "skus is empty: name the products, each by its SKU, and their number as expected_count.")]
    [InlineData(Delete, "no count", "expected_count is required: the number of products the call names, so products lost on the way are found.")]
    [InlineData(PutOnSale, "wrong count", "expected 3 products, received 2: products were lost on the way. Send the call again.")]
    [InlineData(Delete, "count of 1", "expected 1 product, received 2: the call holds more products than expected_count says. Send the call again with the right count.")]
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
            arguments["expected_count"] = kind switch { "wrong count" => 3, "count of 1" => 1, _ => 2 };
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
    // product named twice (by SKU, then by id); nothing is saved or queued. As the Agent approvals screen draws a preview,
    // the summary with the products by category is the first warning, the table shows the products the action changes,
    // and the refused products follow, each with its reason.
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
        var summary = "Hides 1 product: the storefront does not list it. By category: Printers > Laser 1. Unchanged: 1 product. Refused: 3 products.";
        Assert.Equal(summary, GetText(json, "summary"));
        Assert.Equal((5, 1, 1, 3), (Count(json, "product_count"), Count(json, "change_count"), Count(json, "unchanged_count"), Count(json, "refused_count")));
        Assert.False(json.TryGetProperty("delete_count", out _));
        Assert.Equal(["X-100: Laser printer -> hidden"], GetChanges(json));
        Assert.Equal(
        [
            summary,
            "3 products refused: approval changes the others.",
            "Row 3 (NOPE-1): SKU 'NOPE-1' is not among the products you may work on in store 'store-x'. search_products finds products by name.",
            "Row 4 (x-p1): It names the same product as row 1: a call changes a product once.",
            "Row 5: An empty name: name each product by its SKU, or by its id.",
        ], GetTexts(json, "warnings"));
        Assert.False(json.TryGetProperty("refused", out _));
        Assert.False(json.TryGetProperty("products", out _));
        Assert.Equal("The products are sold by Store V, Store X.", GetText(json, "sold_by"));
        Assert.True(json.GetProperty("dry_run").GetBoolean());
        Assert.Equal("After approval a background job works through the products in batches; get_job_status follows it. Its result counts and lists " +
            "the refused and failed products; get_job_status shows a long list shortened, its first 20 with the count.", GetText(json, "next_step"));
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
        Assert.Equal("Makes 1 product not buyable: the storefront lists it. By category: Printers > Laser 1.", GetText(json, "summary"));
        Assert.Equal(["X-100: Laser printer -> not buyable"], GetChanges(json));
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
        Assert.Equal(["X-100: Laser printer -> hidden", "X-100-B: Product X-100-B -> hidden"], GetChanges(json));
        // The variation the call does not name keeps its state, so it is not counted.
        Assert.Equal("Hides 2 products: the storefront does not list them. By category: Printers > Laser 2.", GetText(json, "summary"));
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
        Assert.Equal("Puts 1 product on sale. By category: Printers 1. Unchanged: 1 product.", GetText(json, "summary"));
        Assert.Equal(["X-200: Old printer -> on sale"], GetChanges(json));
    }

    // The dry run checks the products a batch at a time, as the job does: a search provider returns at most so many
    // documents a request, and the test index refuses a request of more than 100.
    [Fact]
    public async Task PutOnSale_DryRun_ChecksTheProductsABatchAtATime()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var products = Enumerable.Range(1, ProductActionJob.BatchSize + 1).Select(x => Product($"n-{x}", $"N-{x}", PrintersX, isActive: false)).ToList();
        data.Products.AddRange(products);
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), PutOnSale, products.Select(x => x.Code).ToArray());

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("Puts 101 products on sale. By category: Printers 101.", GetText(json, "summary"));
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
        Assert.Equal("Puts 1 product on sale. By category: Printers 1. Refused: 2 products.", GetText(json, "summary"));
        var warnings = GetTexts(json, "warnings");
        Assert.Contains("Row 1 (X-200): Something else keeps it from being bought: The product is not in the search index. get_product shows how to fix it.", warnings);
        Assert.Contains("Row 2 (X-100): Something else keeps it from being bought: A category above the product is not active. get_product shows how to fix it.", warnings);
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

    // The sale tools change only flags, but the job saves the whole product through ItemService, whose validators fail the
    // whole batch that holds a product they refuse, such as one saved before with a SKU the save does not take now. The plan
    // runs them: the product is refused with their messages and where to fix it, the others are planned, and the job saves
    // them.
    [Fact]
    public async Task SaleTools_AProductTheSaveWouldRefuse_IsRefusedInThePlan_AndTheJobSavesTheOthers()
    {
        // Arrange: the save of a batch that holds OLD&1 fails, as ItemService's validators fail it
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Products.Add(Product("x-old", "OLD&1", PrintersX, isActive: false));
        data.FailingSaves.Add("OLD&1");
        await using var harness = CreateHarness(data);
        const string reason = "SKU 'OLD&1' cannot be saved: product code contains illegal chars. Fix the product with save_products or in the back office.";

        // Act
        var offSale = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "OLD&1"], mode: "not_buyable");
        var onSale = await RunAsync(harness, ProductManager(), PutOnSale, ["X-200", "OLD&1"]);
        var offSaleJob = await RunJobAsync(data, ProductActions.TakeOffSale, ["X-100", "OLD&1"], ProductActions.NotBuyable);
        var onSaleJob = await RunJobAsync(data, ProductActions.PutOnSale, ["X-200", "OLD&1"]);

        // Assert
        var offSaleJson = offSale.EnsureSucceeded().Json;
        Assert.Equal("Makes 1 product not buyable: the storefront lists it. By category: Printers > Laser 1. Refused: 1 product.", GetText(offSaleJson, "summary"));
        Assert.Equal(["X-100: Laser printer -> not buyable"], GetChanges(offSaleJson));
        Assert.Contains($"Row 2 (OLD&1): {reason}", GetTexts(offSaleJson, "warnings"));
        var onSaleJson = onSale.EnsureSucceeded().Json;
        Assert.Equal("Puts 1 product on sale. By category: Printers 1. Refused: 1 product.", GetText(onSaleJson, "summary"));
        Assert.Contains($"Row 2 (OLD&1): {reason}", GetTexts(onSaleJson, "warnings"));
        Assert.Equal(["save products X-100", "save products X-200"], data.Writes);
        Assert.Equal((1, 1, 0), (Count(offSaleJob.Result, "changed_count"), Count(offSaleJob.Result, "refused_count"), Count(offSaleJob.Result, "failed_count")));
        Assert.Equal(reason, GetText(offSaleJob.Result.GetProperty("refused")[0], "reason"));
        Assert.Equal((1, 1, 0), (Count(onSaleJob.Result, "changed_count"), Count(onSaleJob.Result, "refused_count"), Count(onSaleJob.Result, "failed_count")));
        Assert.Equal(reason, GetText(onSaleJob.Result.GetProperty("refused")[0], "reason"));
    }

    // Only a product the call saves meets the save's checks: one the call leaves as it is, and one it deletes, which saves
    // nothing, are not refused for what the validators refuse now.
    [Fact]
    public async Task Tools_AProductTheSaveWouldRefuse_IsNotRefusedWhenTheCallDoesNotSaveIt()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(Product("x-old", "OLD&1", PrintersX, isActive: false));
        await using var harness = CreateHarness(data);

        // Act
        var hidden = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "OLD&1"], mode: "hidden");
        var deleted = await RunAsync(harness, ProductManager(), Delete, ["OLD&1"]);

        // Assert
        var hiddenJson = hidden.EnsureSucceeded().Json;
        Assert.Equal((1, 1, 0), (Count(hiddenJson, "change_count"), Count(hiddenJson, "unchanged_count"), Count(hiddenJson, "refused_count")));
        var deletedJson = deleted.EnsureSucceeded().Json;
        Assert.Equal((1, 0), (Count(deletedJson, "delete_count"), Count(deletedJson, "refused_count")));
    }

    // The plan checks with the validators the platform registers, on the product as the call saves it: a solution's own
    // validator, registered in their place, that asks an active product for a vendor refuses the inactive X-200, which has
    // none, once the call makes it active.
    [Fact]
    public async Task PutOnSale_ASolutionsOwnValidator_ChecksTheProductAsTheCallSavesIt()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => x.AddSingleton<AbstractValidator<CatalogProduct>, ActiveNeedsVendorValidator>());

        // Act
        var result = await RunAsync(harness, ProductManager(), PutOnSale, ["X-200"]);

        // Assert
        Assert.Equal("Nothing to change: 1 product refused. Row 1 (X-200): SKU 'X-200' cannot be saved: An active product needs a vendor. Fix the " +
            "product with save_products or in the back office.", result.Error);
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
        var one = await RunAsync(harness, ProductManager(), Delete, ["X-100"]);

        // Assert
        var json = all.EnsureSucceeded().Json;
        // The variations count in their product's category.
        var summary = "Deletes 2 products and their 2 variations. By category: Printers > Laser 3, Printers 1.";
        Assert.Equal(summary, GetText(json, "summary"));
        Assert.Equal((2, 2, 2), (Count(json, "product_count"), Count(json, "delete_count"), Count(json, "variation_count")));
        Assert.False(json.TryGetProperty("change_count", out _));
        Assert.Equal(["X-100: Laser printer -> deleted, with 2 variations", "X-200: Old printer -> deleted"], GetChanges(json));
        Assert.Equal([summary, "Deleting cannot be undone: the products go with their variations, prices and stock."], GetTexts(json, "warnings"));
        // A variation the call names is counted as a product, not again as a variation.
        Assert.Equal("Deletes 2 products and their 1 variation. By category: Printers > Laser 3.", GetText(named.EnsureSucceeded().Json, "summary"));
        Assert.Equal("Deletes 1 product and its 2 variations. By category: Printers > Laser 3.", GetText(one.EnsureSucceeded().Json, "summary"));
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
        var warnings = GetTexts(json, "warnings");
        var notFound = "SKU 'LEAK-Y-100' is not among the products you may work on in store 'store-v'. search_products finds products by name.";
        Assert.Contains($"Row 2 (LEAK-Y-100): {notFound}", warnings);
        Assert.Contains($"Row 3 ({Drill}): {notFound.Replace("LEAK-Y-100", Drill)}", warnings);
        // The summary counts and the table name only the product found, by its path in X: B may not read V's categories.
        Assert.Equal("Hides 1 product: the storefront does not list it. By category: Printers > Laser 1. Refused: 2 products.", GetText(json, "summary"));
        Assert.Equal(["X-100: Laser printer -> hidden"], GetChanges(json));
        Assert.Equal("The products are sold by Store V, Store X.", GetText(json, "sold_by"));
        Assert.DoesNotContain(Marker, json.GetRawText().Replace("LEAK-Y-100", string.Empty).Replace(Drill, string.Empty));
    }

    // A SKU two catalogs of the store hold is refused: the dry run names the products' ids, the job's result, kept for the
    // requester, no catalog; an id names one product.
    [Fact]
    public async Task Tools_ASkuTwoCatalogsHold_IsRefused_AndAnIdNamesOneProduct()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Products.Add(Product("LEAK-Y-p2", "X-100", ToolsY, catalogId: CatalogY));
        await using var harness = CreateHarness(data);

        // Act
        var dryRun = await RunAsync(harness, ProductManager(), PutOnSale, ["X-100", "X-200"], storeId: StoreV);
        var byId = await RunAsync(harness, ProductManager(), TakeOffSale, [LaserPrinter], mode: "hidden", storeId: StoreV);
        var job = await RunJobAsync(data, new ProductActionJobPayload { StoreId = StoreV, UserId = JobUserId, Action = ProductActions.PutOnSale, Skus = ["X-100", "X-200"] });

        // Assert
        Assert.Contains("Row 1 (X-100): SKU 'X-100' is in 2 catalogs of the store: 'Office X' (product id x-p1), 'LEAK-Y Catalog' (product id LEAK-Y-p2). " +
            "Name the product by its id.", GetTexts(dryRun.EnsureSucceeded().Json, "warnings"));
        Assert.Equal(["X-100: Laser printer -> hidden"], GetChanges(byId.EnsureSucceeded().Json));
        Assert.Equal("SKU 'X-100' is in two catalogs of the store: name the product by its id.", GetText(job.Result.GetProperty("refused")[0], "reason"));
    }

    // Two examples of one SKU, products of two catalogs named by their ids, are told apart by their ids: the screen keys the
    // rows of its table by their field.
    [Fact]
    public async Task Tools_TwoExamplesOfOneSku_AreNamedWithTheirIds()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(Product("LEAK-Y-p2", "X-100", ToolsY, catalogId: CatalogY));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, [LaserPrinter, "LEAK-Y-p2"], mode: "hidden", storeId: StoreV);

        // Assert
        Assert.Equal(["X-100 (x-p1): Laser printer -> hidden", "X-100 (LEAK-Y-p2): Product X-100 -> hidden"], GetChanges(result.EnsureSucceeded().Json));
    }

    // A call of up to 30 products shows them all in the table; a longer one shows 20, picked by their SKUs, and says so.
    // The 20 are the ones written out here in every process, and the same products in another order give the same ones.
    [Theory]
    [InlineData(20, null)]
    [InlineData(30, null)]
    [InlineData(31, "N-001 N-002 N-004 N-007 N-009 N-010 N-012 N-013 N-015 N-017 N-018 N-019 N-020 N-021 N-022 N-023 N-024 N-027 N-028 N-029")]
    [InlineData(300, "N-013 N-018 N-036 N-084 N-088 N-095 N-128 N-168 N-172 N-179 N-186 N-196 N-201 N-228 N-233 N-258 N-261 N-262 N-282 N-286")]
    public async Task Tools_ACallOfMoreThan30Products_ShowsTheExamplesOf20(int count, string expected)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var skus = Enumerable.Range(1, count).Select(x => $"N-{x:000}").ToArray();
        data.Products.AddRange(skus.Select(x => Product($"id-{x}", x, PrintersX)));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, skus, mode: "hidden");
        var reversed = await RunAsync(harness, ProductManager(), TakeOffSale, skus.AsEnumerable().Reverse().ToArray(), mode: "hidden");

        // Assert
        var json = result.EnsureSucceeded().Json;
        var fields = GetFields(json);
        Assert.Equal(expected?.Split(' ') ?? skus, fields);
        Assert.Equal(fields.AsEnumerable().Reverse(), GetFields(reversed.EnsureSucceeded().Json));
        var shownLine = string.Create(CultureInfo.InvariantCulture,
            $"The table shows 20 examples of the {count} products; every one is in the arguments, which an approver sees whole in Agent approvals.");
        Assert.Equal(expected != null, GetTexts(json, "warnings").Contains(shownLine));
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"Hides {count} products: the storefront does not list them. By category: Printers {count}."), GetText(json, "summary"));
    }

    // A name of up to 55 characters is shown whole; a longer one shows its first 50 and "...".
    [Fact]
    public async Task Tools_TheTable_CutsANameOfMoreThan55Characters()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var name55 = string.Concat(Enumerable.Repeat("Laser printer ", 4))[..55];
        var name56 = string.Concat(Enumerable.Repeat("Inkjet printer ", 4))[..56];
        data.GetProduct(LaserPrinter).Name = name55;
        data.Products.Add(Product("x-p3", "X-300", PrintersX));
        data.GetProduct("x-p3").Name = name56;
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "X-300"], mode: "hidden");

        // Assert
        Assert.Equal([$"X-100: {name55} -> hidden", $"X-300: {name56[..50]}... -> hidden"], GetChanges(result.EnsureSucceeded().Json));
    }

    // The summary names up to 30 categories, the largest first, then by name; of more, it names 20 and counts the others
    // and their products.
    [Theory]
    [InlineData(30, "Shelf 11 3, Shelf 12 3, Shelf 13 3, Shelf 14 3, Shelf 15 3, Shelf 16 3, Shelf 17 3, Shelf 18 3, Shelf 19 3, Shelf 20 3, " +
        "Shelf 21 3, Shelf 22 3, Shelf 23 3, Shelf 24 3, Shelf 25 3, Shelf 26 3, Shelf 27 3, Shelf 28 3, Shelf 29 3, Shelf 30 3, " +
        "Shelf 01 2, Shelf 02 2, Shelf 03 2, Shelf 04 2, Shelf 05 2, Shelf 06 2, Shelf 07 2, Shelf 08 2, Shelf 09 2, Shelf 10 2")]
    [InlineData(31, "Shelf 12 3, Shelf 13 3, Shelf 14 3, Shelf 15 3, Shelf 16 3, Shelf 17 3, Shelf 18 3, Shelf 19 3, Shelf 20 3, Shelf 21 3, " +
        "Shelf 22 3, Shelf 23 3, Shelf 24 3, Shelf 25 3, Shelf 26 3, Shelf 27 3, Shelf 28 3, Shelf 29 3, Shelf 30 3, Shelf 31 3, " +
        "and 11 more categories with 22 products")]
    public async Task Tools_TheCountsByCategory_NameUpTo30Categories(int categories, string expected)
    {
        // Arrange: a category for each, the last 20 holding 3 products and the others 2
        var data = new CatalogToolsTestData();
        var shelves = Enumerable.Range(1, categories).ToList();
        data.Categories.AddRange(shelves.Select(x => new Category { Id = $"shelf-{x}", Code = $"shelf-{x}", Name = $"Shelf {x:00}", CatalogId = CatalogX, IsActive = true }));
        var products = shelves.SelectMany(x => Enumerable.Range(1, x > categories - 20 ? 3 : 2).Select(y => Product($"s-{x}-{y}", $"S-{x}-{y}", $"shelf-{x}"))).ToList();
        data.Products.AddRange(products);
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, products.Select(x => x.Code).ToArray(), mode: "hidden");

        // Assert
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"Hides {products.Count} products: the storefront does not list them. By category: {expected}."),
            GetText(result.EnsureSucceeded().Json, "summary"));
    }

    // A product named as what happens to it stays in the table.
    [Fact]
    public async Task Tools_AProductNamedAsWhatHappensToIt_StaysInTheTable()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.GetProduct(LaserPrinter).Name = "hidden";
        data.Products.Add(Product("x-p3", "X-300", PrintersX));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "X-300"], mode: "hidden");

        // Assert
        Assert.Equal(["X-100: hidden -> hidden", "X-300: Product X-300 -> hidden"], GetChanges(result.EnsureSucceeded().Json));
    }

    // A product at a catalog's root has no category: it counts under "no category".
    [Fact]
    public async Task Tools_AProductAtACatalogsRoot_CountsUnderNoCategory()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(Product("x-root", "X-ROOT", categoryId: null));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), Delete, ["X-ROOT", "X-100"]);

        // Assert
        Assert.Equal("Deletes 2 products. By category: no category 1, Printers > Laser 1.", GetText(result.EnsureSucceeded().Json, "summary"));
    }

    // The warnings come in one order: the summary, what a deletion cannot undo, how many products the table shows, then the
    // refused products.
    [Fact]
    public async Task DeleteProducts_TheWarnings_ComeInTheirOrder()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var skus = Enumerable.Range(1, 31).Select(x => $"N-{x:000}").ToArray();
        data.Products.AddRange(skus.Select(x => Product($"id-{x}", x, PrintersX)));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), Delete, [.. skus, "NOPE-1"]);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal(
        [
            "Deletes 31 products. By category: Printers 31. Refused: 1 product.",
            "Deleting cannot be undone: the products go with their variations, prices and stock.",
            "The table shows 20 examples of the 31 products; every one is in the arguments, which an approver sees whole in Agent approvals.",
            "1 product refused: approval deletes the others.",
            "Row 32 (NOPE-1): SKU 'NOPE-1' is not among the products you may work on in store 'store-x'. search_products finds products by name. " +
            "A product that is deleted already is not found either.",
        ], GetTexts(json, "warnings"));
    }

    // Up to 30 refused products are named in the warnings, each with its reasons; of more, the first 20, and the job's
    // result counts and lists them all. The answer of a call that changes nothing names them the same way.
    [Theory]
    [InlineData(30, 30, "30 products refused: approval changes the others.")]
    [InlineData(31, 20, "31 products refused: approval changes the others. The first 20 are named; the job's result counts and lists them all, " +
        "and get_job_status shows a long list shortened, its first 20 with the count.")]
    public async Task Tools_RefusedProducts_AreNamedUpTo30(int count, int named, string header)
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var unknown = Enumerable.Range(1, count).Select(x => $"NOPE-{x:00}").ToArray();

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", .. unknown], mode: "hidden");
        var nothing = await RunAsync(harness, ProductManager(), TakeOffSale, unknown, mode: "hidden");

        // Assert
        var warnings = GetTexts(result.EnsureSucceeded().Json, "warnings");
        Assert.Contains(header, warnings);
        Assert.Equal(unknown.Take(named).Select((x, i) => $"Row {i + 2} ({x}): "), warnings.Where(x => x.StartsWith("Row ", StringComparison.Ordinal)).Select(x => x[..(x.IndexOf(':') + 2)]));
        Assert.Equal(named, nothing.Error.Split("Row ").Length - 1);
        Assert.Equal(count > named, nothing.Error.Contains($"And {count - named} more refused products."));
    }

    // Up to 30 products whose variations the call does not name are named; of more, 20 and how many others, a count of
    // thousands with its separator.
    [Theory]
    [InlineData(30, 30, false)]
    [InlineData(31, 20, true)]
    [InlineData(1021, 20, true)]
    public async Task TakeOffSale_ProductsWithVariations_AreNamedUpTo30(int count, int named, bool more)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var skus = Enumerable.Range(1, count).Select(x => $"P-{x:00}").ToArray();
        data.Products.AddRange(skus.Select(x => Product($"id-{x}", x, PrintersX)));
        data.Products.AddRange(skus.Select(x => Product($"id-{x}-v", $"{x}-V", PrintersX, mainProductId: $"id-{x}")));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), TakeOffSale, skus, mode: "hidden");

        // Assert
        var warning = GetTexts(result.EnsureSucceeded().Json, "warnings").Single(x => x.StartsWith("Products with variations", StringComparison.Ordinal));
        Assert.Equal(named, warning.Split(" (1 variation)").Length - 1);
        Assert.Equal(more, warning.Contains(string.Create(CultureInfo.InvariantCulture, $" and {count - named:N0} more.")));
    }

    // An approved run that finds nothing left to change answers with the refusals, and the requester reads that answer
    // with get_pending_change: it names no catalog and no product id.
    [Fact]
    public async Task Tools_Approved_WithNothingLeftToChange_NameNoCatalog()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(Product("LEAK-Y-p2", "X-100", ToolsY, catalogId: CatalogY));
        await using var harness = CreateHarness(data);

        // Act
        var result = await RunAsync(harness, ProductManager(), PutOnSale, ["X-100"], storeId: StoreV, dryRun: false);

        // Assert
        Assert.Contains("Nothing to change: 1 product refused. Row 1 (X-100): SKU 'X-100' is in two catalogs of the store: name the product by its id.",
            result.Error);
        Assert.DoesNotContain("Office X", result.Error);
        Assert.DoesNotContain("LEAK-Y", result.Error);
        Assert.DoesNotContain("x-p1", result.Error);
        Assert.Empty(data.Jobs.Jobs);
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
        // The approved run answers with the job handle alone: the submitted change keeps the dry run's preview.
        Assert.Null(request.Preview);
        Assert.False(result.EnsureSucceeded().Json.TryGetProperty("preview", out _));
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
    // The outlines count the products by category in the preview: the dry run reads them, the job does not.
    [Fact]
    public async Task DeleteProducts_ReadTheOutlines_OnlyForThePreview()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        await using var harness = CreateHarness(data);

        // Act
        await RunAsync(harness, ProductManager(), Delete, ["X-100"]);
        var dryRunReads = data.ProductReads.ToList();
        data.ProductReads.Clear();
        await RunJobAsync(data, ProductActions.Delete, ["X-100"]);

        // Assert
        Assert.Contains(ProductActionPlanner.DeleteResponseGroup, dryRunReads);
        Assert.NotEmpty(data.ProductReads);
        Assert.DoesNotContain(data.ProductReads, x => x.Contains("Outlines", StringComparison.OrdinalIgnoreCase));
    }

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
            Arguments = JsonSerializer.Serialize(new { store_id = StoreX, mode = "hidden", skus = SkuOfX, expected_count = 1 }),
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

    // A change another user approved does only what its requester may do too: the job deletes the product the requester may
    // delete and refuses the other one with the requester's reason, as the requester's dry run gave it.
    [Fact]
    public async Task Job_ForAnotherRequester_DeletesOnlyWhatTheRequesterMayDelete()
    {
        // Arrange
        var requester = McpTestUser.Create("deleter-of-x").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions])
            .WithScopedPermission("catalog:delete", CatalogScope, CatalogX);
        var data = new CatalogToolsTestData { JobUser = ProductManager(), Requester = requester };

        // Act
        var context = await RunJobAsync(data, new ProductActionJobPayload
        {
            StoreId = StoreV, UserId = JobUserId, RequesterId = RequesterId, Action = ProductActions.Delete, Skus = ["X-100", "LEAK-Y-100"],
        });

        // Assert
        Assert.Equal(["delete products X-100"], data.Writes);
        var refused = Assert.Single(context.Result.GetProperty("refused").EnumerateArray());
        Assert.Equal((2, "Your catalog:products:delete permission does not cover the catalog of SKU 'LEAK-Y-100'."),
            (refused.GetProperty("row").GetInt32(), GetText(refused, "reason")));
        Assert.Equal((1, 1), (Count(context.Result, "deleted_count"), Count(context.Result, "refused_count")));
    }

    // A product of a catalog the requester may not read is not found for the requester: the job leaves it as it is, and the
    // reason names nothing of its catalog.
    [Fact]
    public async Task Job_ForAnotherRequester_TakesOffSaleOnlyWhatTheRequesterMayChange()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager(), Requester = BuilderOf(CatalogX) };

        // Act
        var context = await RunJobAsync(data, new ProductActionJobPayload
        {
            StoreId = StoreV, UserId = JobUserId, RequesterId = RequesterId, Action = ProductActions.TakeOffSale, Mode = ProductActions.Hidden,
            Skus = ["X-100", "LEAK-Y-100"],
        });

        // Assert
        Assert.Equal(["save products X-100"], data.Writes);
        Assert.True(data.GetProduct(Drill).IsActive);
        var refused = Assert.Single(context.Result.GetProperty("refused").EnumerateArray());
        Assert.Equal("SKU 'LEAK-Y-100' is not among the products you may work on in store 'store-v'. search_products finds products by name.",
            GetText(refused, "reason"));
        Assert.DoesNotContain(Marker, context.Result.GetRawText().Replace("LEAK-Y-100", string.Empty));
    }

    // A SKU the requester finds in another catalog than the user who runs the change is refused: the job changes no product
    // the requester did not name.
    [Fact]
    public async Task Job_ASkuTheRequesterFindsInAnotherCatalog_IsRefused()
    {
        // Arrange: X-100 is in X and in Y; the requester reads X, the user who runs the change Y
        var data = new CatalogToolsTestData { JobUser = BuilderOf(CatalogY), Requester = BuilderOf(CatalogX) };
        data.Products.Add(Product("LEAK-Y-p2", "X-100", ToolsY, catalogId: CatalogY));

        // Act
        var context = await RunJobAsync(data, new ProductActionJobPayload
        {
            StoreId = StoreV, UserId = JobUserId, RequesterId = RequesterId, Action = ProductActions.Delete, Skus = ["X-100"],
        });

        // Assert
        Assert.Empty(data.Writes);
        Assert.Equal("SKU 'X-100' names another product for the user who runs the change: name the product by its id.",
            GetText(Assert.Single(context.Result.GetProperty("refused").EnumerateArray()), "reason"));
    }

    // The approved run of a change another user approved plans for its requester too: a call of products the requester may
    // not delete is refused with the requester's reasons, and the job of the others carries the requester.
    [Fact]
    public async Task Tools_ApprovedForAnotherRequester_PlanForTheRequesterToo()
    {
        // Arrange
        var requester = McpTestUser.Create("deleter-of-x").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions])
            .WithScopedPermission("catalog:delete", CatalogScope, CatalogX);
        var data = new CatalogToolsTestData { Requester = requester };
        await using var harness = CreateHarness(data);

        // Act
        var refused = await CallApprovedChangeAsync(harness, ProductManager(), Delete, new { store_id = StoreV, skus = SkuOfY, expected_count = 1 },
            RequesterId);
        var queued = await CallApprovedChangeAsync(harness, ProductManager(), Delete, new { store_id = StoreV, skus = SkusOfXAndY, expected_count = 2 },
            RequesterId);

        // Assert
        Assert.Equal("Nothing to change: 1 product refused. Row 1 (LEAK-Y-100): Your catalog:products:delete permission does not cover the catalog of SKU " +
            "'LEAK-Y-100'.", refused.Error);
        queued.EnsureSucceeded();
        var payload = Assert.IsType<ProductActionJobPayload>(Assert.Single(data.Jobs.Jobs).Payload);
        Assert.Equal((ApprovedChangeId, RequesterId), (payload.PendingChangeId, payload.RequesterId));
        Assert.Empty(data.Writes);
    }

    // The job records its result before it reports progress, which the MCP module saves with the result recorded so far.
    [Fact]
    public async Task Job_RecordsTheResult_BeforeItReportsProgress()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        var products = Enumerable.Range(1, ProductActionJob.BatchSize + 1).Select(x => Product($"n-{x}", $"N-{x}", PrintersX, isActive: false)).ToList();
        data.Products.AddRange(products);

        // Act
        var context = await RunJobAsync(data, ProductActions.PutOnSale, products.Select(x => x.Code).ToArray());

        // Assert
        Assert.Equal([ProductActionJob.BatchSize, ProductActionJob.BatchSize + 1],
            context.ResultsAtReports.Select(x => x.ValueKind == JsonValueKind.Object ? Count(x, "changed_count") : 0));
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

    // Products of two catalogs that one store sells from: each store is named once.
    [Fact]
    public async Task Tools_ProductsOfSeveralCatalogs_NameEachStoreOnce()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);

        // Act
        var dryRun = await RunAsync(harness, ProductManager(), TakeOffSale, ["X-100", "LEAK-Y-100"], mode: "hidden", storeId: StoreV);

        // Assert
        Assert.Equal("The products are sold by Store V, Store X, Store Y.", GetText(dryRun.EnsureSucceeded().Json, "sold_by"));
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

    // The fields of the preview's table: the examples' SKUs, in the call's order.
    private static List<string> GetFields(JsonElement preview)
    {
        return preview.GetProperty("changes").EnumerateArray().Select(x => GetText(x, "field")).ToList();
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

    // A solution's product validator, which asks an active product for a vendor.
    private sealed class ActiveNeedsVendorValidator : AbstractValidator<CatalogProduct>
    {
        public ActiveNeedsVendorValidator()
        {
            RuleFor(x => x.Vendor).NotEmpty().When(x => x.IsActive == true).WithMessage("An active product needs a vendor.");
        }
    }
}
