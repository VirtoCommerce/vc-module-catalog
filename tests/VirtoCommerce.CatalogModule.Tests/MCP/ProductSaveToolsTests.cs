using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CatalogModule.Core.Extensions;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.MCP.Jobs;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Tools;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.MCP.Testing;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// save_products over the test data: the store X sells the catalog X (Printers > Laser, with X-100 in Laser and the inactive
// X-200 in Printers); the store V sells the virtual catalog V, whose own category Office links X's Printers and Y's Tools.
// The dry run plans, the approved run queues the job, and the tests run the job's handler themselves.
[Trait("Category", "Unit")]
public class ProductSaveToolsTests
{
    private const string Tool = "save_products";

    // A new product's SEO record is a slug, which needs the code pages the platform registers at startup.
    static ProductSaveToolsTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // The role's product permissions: catalog:products:create is not covered by catalog:update.
    private static ClaimsPrincipal ProductManager()
    {
        return McpTestUser.Create("product-manager").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update",
            "catalog:products:create"]);
    }

    private static McpTestUser ProductManagerOf(string catalogId)
    {
        var user = McpTestUser.Create($"product-manager-of-{catalogId}").WithPermissions("catalog:access", "store:read");
        foreach (var permission in CatalogReadPermissions.Concat(["catalog:update", "catalog:products:create"]))
        {
            user.WithScopedPermission(permission, CatalogScope, catalogId);
        }

        return user;
    }

    [Fact]
    public async Task SaveProducts_IsSeenWithCatalogUpdate_NotByAReader()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var manager = harness.GetVisibleToolNames(ProductManager());
        var reader = harness.GetVisibleToolNames(ManagerOf(CatalogX));

        // Assert
        Assert.Contains(Tool, manager);
        Assert.DoesNotContain(Tool, reader);
    }

    // The count guards the rows, and products_file means the client's hook did not run: both are refused before anything.
    [Theory]
    [InlineData("file", "products_file reached the server, so the client's hook that sends the file is not installed")]
    [InlineData("no count", "expected_count is required: the number of rows the call holds")]
    [InlineData("wrong count", "expected 3 rows, received 2: rows were lost on the way. Send the call again.")]
    [InlineData("count of 1", "expected 1 row, received 2: the call holds more rows than expected_count says. Send the call again with the right count.")]
    [InlineData("no rows", "products is empty: send the rows")]
    public async Task SaveProducts_TheRowsOfTheCall_AreCheckedFirst(string kind, string error)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", name = "A" }, new { sku = "X-200", name = "B" }];
        object arguments = kind switch
        {
            "file" => new { store_id = StoreX, products_file = "C:\\rows.json", expected_count = 2, dryRun = true },
            "no count" => new { store_id = StoreX, products = rows, dryRun = true },
            "wrong count" => new { store_id = StoreX, products = rows, expected_count = 3, dryRun = true },
            "count of 1" => new { store_id = StoreX, products = rows, expected_count = 1, dryRun = true },
            _ => new { store_id = StoreX, products = Array.Empty<object>(), expected_count = 0, dryRun = true },
        };

        // Act
        var result = await CallAsync(harness, ProductManager(), Tool, arguments);

        // Assert
        Assert.Contains(error, result.Error);
        Assert.Empty(data.Writes);
    }

    [Fact]
    public async Task SaveProducts_MoreRowsThanACallTakes_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var rows = Enumerable.Range(1, ProductSaveTools.MaxRows + 1).Select(x => (object)new { sku = $"N-{x}" }).ToArray();

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        Assert.Contains("5,001 rows were sent; a call takes at most 5,000. Send them in several calls.", result.Error);
    }

    [Fact]
    public async Task SaveProducts_DryRun_PlansNewChangedAndUnchangedRows_AndSavesNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        object[] rows =
        [
            new { sku = "NEW-1", name = "Inkjet 5", category = "Printers > Laser" },
            new { sku = "X-100", name = "Laser printer II" },
            new { sku = "X-200", name = "Old printer" },
        ];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        var summary = "Creates 1 product and updates 1 product. By category: Printers > Laser 2. Unchanged: 1 row.";
        Assert.Equal(summary, GetText(json, "summary"));
        Assert.Equal([summary], GetTexts(json, "warnings"));
        // Each example's line, then the fields it changes: what the agent sees is what the approver sees.
        Assert.Equal(
        [
            "NEW-1: -> created: Inkjet 5", "NEW-1 category: -> Printers > Laser", "NEW-1 name: -> Inkjet 5",
            "X-100: Laser printer -> updated: name", "X-100 name: Laser printer -> Laser printer II",
        ], GetChanges(json));
        Assert.False(json.TryGetProperty("refused", out _));
        Assert.Equal(1, json.GetProperty("create_count").GetInt32());
        Assert.Equal(1, json.GetProperty("update_count").GetInt32());
        Assert.Equal(1, json.GetProperty("unchanged_count").GetInt32());
        Assert.Equal(0, json.GetProperty("refused_count").GetInt32());
        Assert.True(json.GetProperty("dry_run").GetBoolean());
        Assert.Equal("After approval a background job saves the rows in batches; get_job_status follows it. Its result counts and lists the refused " +
            "and failed rows and the images not found; get_job_status shows a long list shortened, its first 20 with the count.", GetText(json, "next_step"));
        Assert.Empty(data.Writes);
        Assert.Empty(data.Jobs.Jobs);
    }

    // A row that cannot be saved is refused with its reason; the other rows go on.
    [Fact]
    public async Task SaveProducts_ARowThatCannotBeSaved_RefusesOnlyItself()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] rows =
        [
            new { sku = "X-100", name = "Laser printer II" },
            new { sku = "NEW-2", name = "Scanner", category = "Printers", colour = "red" },
            new { sku = "NEW-3", name = "Plotter", category = "Plotters" },
            new { sku = "NEW-4", category = "Printers" },
            new { sku = "NEW-5", name = "Copier", category = "Printers", active = "yes" },
            new { sku = "X-100", name = "Again" },
            new { name = "No SKU" },
            new { sku = "NEW-6", name = "Fax" },
        ];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal(7, json.GetProperty("refused_count").GetInt32());
        Assert.Contains("7 rows refused: approval saves the others.", GetTexts(json, "warnings"));
        var refused = GetRefusals(json);
        Assert.StartsWith("'colour' is not a field of a product row. A row takes sku, name, category, parent_sku", refused[2]);
        Assert.Contains("'Plotters'", refused[3]);
        Assert.Equal("SKU 'NEW-4' is new: a new product needs name.", refused[4]);
        Assert.Equal("'active' has a value of the wrong type.", refused[5]);
        Assert.Equal("SKU 'X-100' is in row 1 too: a call saves a product once.", refused[6]);
        Assert.Equal("sku is required: the key of every row.", refused[7]);
        Assert.Equal("SKU 'NEW-6' is new: a new product needs category, its path as get_catalog_structure shows it, or its id.", refused[8]);
        Assert.Equal(1, json.GetProperty("update_count").GetInt32());
    }

    // A SKU two catalogs of the store hold is refused: the dry run names the catalogs, the job's result names none.
    [Fact]
    public async Task SaveProducts_ASkuTwoCatalogsHold_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Products.Add(new CatalogProduct { Id = "y-dup", Code = "X-100", Name = "Duplicate", CatalogId = CatalogY, CategoryId = ToolsY, Properties = [] });
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", name = "Laser printer II" }];

        // Act
        var dryRun = await SaveAsync(harness, ProductManager(), StoreV, rows);
        var job = await RunJobAsync(data, new ProductSaveJobPayload { StoreId = StoreV, UserId = JobUserId, Products = [JsonSerializer.SerializeToElement(rows[0])] });

        // Assert
        Assert.Contains("SKU 'X-100' is in catalogs 'Office X' and 'LEAK-Y Catalog' of the store: a row names one product.", dryRun.Error);
        Assert.Equal("SKU 'X-100' is in two catalogs of the store: a row names one product.", GetText(job.Result.GetProperty("refused")[0], "reason"));
    }

    // An approved run that finds nothing left to change answers with the refusals, and the requester reads that answer
    // with get_pending_change: it names no catalog and no product id.
    [Fact]
    public async Task SaveProducts_Approved_WithNothingLeftToChange_NamesNoCatalog()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(new CatalogProduct { Id = "y-dup", Code = "X-100", Name = "Duplicate", CatalogId = CatalogY, CategoryId = ToolsY, Properties = [] });
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", name = "Laser printer II" }];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreV, rows, dryRun: false);

        // Assert
        Assert.Contains("Nothing to change: 1 row refused, the others change nothing. Row 1 (X-100): SKU 'X-100' is in two catalogs of the store: " +
            "a row names one product.", result.Error);
        Assert.DoesNotContain("Office X", result.Error);
        Assert.DoesNotContain("LEAK-Y", result.Error);
        Assert.DoesNotContain("y-dup", result.Error);
        Assert.Empty(data.Jobs.Jobs);
    }

    // A category the tree shows but whose products the user may not read takes no product; a product does not move to
    // another catalog.
    [Fact]
    public async Task SaveProducts_ACategoryOfACatalogWhoseProductsTheUserMayNotRead_OrOfAnotherCatalog_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var user = ProductManagerOf(CatalogX);
        foreach (var permission in CatalogReadPermissions)
        {
            user.WithScopedPermission(permission, CatalogScope, CatalogV);
        }

        user.WithScopedPermission("catalog:categories:read", CatalogScope, CatalogY);

        // Act
        var notReadable = await SaveAsync(harness, user, StoreV, [new { sku = "NEW-7", name = "Drill", category = "Office > LEAK-Y Tools" }]);
        var otherCatalog = await SaveAsync(harness, ProductManager(), StoreV, [new { sku = "X-100", category = "Office > LEAK-Y Tools" }]);

        // Assert
        Assert.Contains("Category 'Office > LEAK-Y Tools' was not found in the store's catalog.", notReadable.Error);
        Assert.Contains("Category 'Office > LEAK-Y Tools' is in another catalog than SKU 'X-100': a product moves to another catalog in the back office.", otherCatalog.Error);
    }

    // A new product needs catalog:products:create, which catalog:update does not give.
    [Fact]
    public async Task SaveProducts_ANewProductWithoutTheCreatePermission_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await SaveAsync(harness, CatalogBuilder(), StoreX, [new { sku = "NEW-1", name = "Inkjet 5", category = "Printers" }]);

        // Assert
        Assert.Contains("Your catalog:products:create permission does not cover the catalog of SKU 'NEW-1'.", result.Error);
    }

    // Flags and texts a row names are set; the rest of the product stays.
    [Fact]
    public async Task Job_TheFieldsARowNames_AreSet()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };

        // Act
        await RunJobAsync(data, [new { sku = "X-200", active = true, buyable = false, track_inventory = false, gtin = "0193015459817", manufacturer_part_number = "W1A53A" }]);

        // Assert
        var product = data.GetProduct(OldPrinter);
        Assert.Equal((true, false, false, "0193015459817", "W1A53A", "Old printer"),
            (product.IsActive, product.IsBuyable, product.TrackInventory, product.Gtin, product.ManufacturerPartNumber, product.Name));
    }

    // Rows go to the job's batches products first: a variation listed before its parent, a batch earlier, is saved after it.
    [Fact]
    public async Task Job_AVariationListedBeforeItsParent_IsSavedAfterIt()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        var rows = new List<object> { new { sku = "V-1", name = "Tee, black", parent_sku = "P-1" } };
        // N-1 (row 2) has no name, so it is refused in the first batch; its variation V-9 comes in the second.
        rows.AddRange(Enumerable.Range(1, ProductSaveJob.BatchSize).Select(x => (object)new { sku = $"N-{x}", name = x == 1 ? null : $"Product {x}", category = "Printers" }));
        rows.Add(new { sku = "P-1", name = "Tee", category = "Printers" });
        rows.Add(new { sku = "V-9", name = "Variation 9", parent_sku = "N-1" });

        // Act
        var context = await RunJobAsync(data, rows.ToArray());

        // Assert
        Assert.Equal(data.Products.Single(x => x.Code == "P-1").Id, data.Products.Single(x => x.Code == "V-1").MainProductId);
        var refused = context.Result.GetProperty("refused").EnumerateArray().ToDictionary(x => GetText(x, "sku"), x => GetText(x, "reason"));
        Assert.Equal("Its parent, row 2 (SKU 'N-1'), was refused.", refused["V-9"]);
    }

    // The service applies only the rows without errors.
    [Fact]
    public async Task Service_AppliesOnlyTheRowsWithoutErrors()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var services = new ServiceCollection();
        AddToolServices(services, data);
        var setupService = services.BuildServiceProvider().GetRequiredService<IProductSetupService>();
        var product = new CatalogProduct { Id = "new-1", Code = "NEW-1", Name = "Refused", CatalogId = CatalogX, CategoryId = PrintersX, Properties = [] };
        var row = new ProductSetupRow { Number = 1, Sku = "NEW-1", Product = product, IsNewProduct = true, Errors = ["Refused."] };

        // Act
        await setupService.ApplyAsync(data.Stores[0], [row]);

        // Assert
        Assert.Empty(data.Writes);
    }

    [Fact]
    public async Task SaveProducts_RowsThatChangeNothing_AreRefusedWithTheirReasons()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] rows = [new { sku = "X-200", name = "Old printer" }, new { sku = "NEW-4", category = "Printers" }];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        Assert.Contains("Nothing to change: 1 row refused, the others change nothing. Row 2 (NEW-4): SKU 'NEW-4' is new: a new product needs name.", result.Error);
    }

    // The approved run plans the rows again and queues the job; nothing is saved before the job runs.
    [Fact]
    public async Task SaveProducts_Approved_QueuesTheJob()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "NEW-1", name = "Inkjet 5", category = "Printers > Laser" }, new { sku = "X-100", name = "Laser printer II" }];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows, dryRun: false);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("Save 2 products in store 'Store X'", GetText(json, "title"));
        var (handler, payload, request) = Assert.Single(data.Jobs.Jobs);
        Assert.Equal(typeof(ProductSaveJob), handler);
        var jobPayload = Assert.IsType<ProductSaveJobPayload>(payload);
        Assert.Equal(StoreX, jobPayload.StoreId);
        Assert.Equal(2, jobPayload.Products.Count);
        Assert.Equal(2, request.TotalCount);
        // The approved run answers with the job handle alone: the submitted change keeps the dry run's preview.
        Assert.Null(request.Preview);
        Assert.False(json.TryGetProperty("preview", out _));
        Assert.Empty(data.Writes);
    }

    [Fact]
    public async Task SaveProducts_ApprovedOneRow_TitlesTheJobInTheSingular()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, [new { sku = "X-100", name = "Laser printer II" }], dryRun: false);

        // Assert
        Assert.Equal("Save 1 product in store 'Store X'", GetText(result.EnsureSucceeded().Json, "title"));
    }

    // The job saves the rows, counts what it did and names every refused row.
    [Fact]
    public async Task Job_SavesTheRows_AndRecordsWhatItDid()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        object[] rows =
        [
            new { sku = "NEW-1", name = " Inkjet 5 ", category = "Printers > Laser" },
            new { sku = "X-100", name = "Laser printer II" },
            new { sku = "X-200", name = "Old printer" },
            new { sku = "BAD-1", category = "Printers" },
        ];

        // Act
        var context = await RunJobAsync(data, rows);

        // Assert
        var created = data.Products.Single(x => x.Code == "NEW-1");
        Assert.Equal((CatalogX, LaserX, "Inkjet 5"), (created.CatalogId, created.CategoryId, created.Name));
        Assert.Equal("inkjet-5", Assert.Single(created.SeoInfos).SemanticUrl);
        Assert.Equal("Laser printer II", data.GetProduct(LaserPrinter).Name);
        var result = context.Result;
        Assert.Equal((4, 1, 1, 1, 1, 0), (Count(result, "row_count"), Count(result, "created_count"), Count(result, "updated_count"),
            Count(result, "unchanged_count"), Count(result, "refused_count"), Count(result, "failed_count")));
        var refused = Assert.Single(result.GetProperty("refused").EnumerateArray());
        Assert.Equal((4, "BAD-1", "SKU 'BAD-1' is new: a new product needs name."), (refused.GetProperty("row").GetInt32(), GetText(refused, "sku"), GetText(refused, "reason")));
        Assert.Equal("2 of the 2 products created or updated are in the search index now; the rest follow as the index catches up.", GetText(result, "index"));
        Assert.Equal("4 of 4 rows: 1 created, 1 updated, 1 unchanged, 1 refused, 0 failed.", Assert.Single(context.Reports).Message);
    }

    // One product: the job's result says in the singular whether the search index has it.
    [Theory]
    [InlineData(false, "The product created or updated is in the search index now.")]
    [InlineData(true, "The product created or updated is not in the search index yet; it follows as the index catches up.")]
    public async Task Job_OneProduct_SaysWhetherTheSearchIndexHasIt(bool notIndexed, string expected)
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        if (notIndexed)
        {
            data.NotIndexed.Add(LaserPrinter);
        }

        // Act
        var context = await RunJobAsync(data, [new { sku = "X-100", name = "Laser printer II" }]);

        // Assert
        Assert.Equal(expected, GetText(context.Result, "index"));
    }

    // The same rows again change nothing: rows are matched by SKU.
    [Fact]
    public async Task Job_TheSameRowsAgain_ChangeNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        object[] rows = [new { sku = "NEW-1", name = "Inkjet 5", category = "Printers > Laser" }, new { sku = "X-100", name = "Laser printer II" }];
        await RunJobAsync(data, rows);
        var products = data.Products.Count;

        // Act
        var context = await RunJobAsync(data, rows);

        // Assert
        Assert.Equal((0, 0, 2), (Count(context.Result, "created_count"), Count(context.Result, "updated_count"), Count(context.Result, "unchanged_count")));
        Assert.Equal(products, data.Products.Count);
    }

    // The job of an approved change reads the rows the change keeps.
    [Fact]
    public async Task Job_ReadsTheRowsOfTheApprovedChange()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.PendingChanges.Add(new McpPendingChange
        {
            Id = "change-1",
            Arguments = JsonSerializer.Serialize(new { store_id = StoreX, expected_count = 1, products = new[] { new { sku = "X-100", name = "From the change" } } }),
        });
        var payload = new ProductSaveJobPayload { PendingChangeId = "change-1", StoreId = StoreX, UserId = JobUserId };

        // Act
        var context = await RunJobAsync(data, payload);

        // Assert
        Assert.Equal("From the change", data.GetProduct(LaserPrinter).Name);
        Assert.Equal(1, Count(context.Result, "updated_count"));
    }

    // A batch that fails counts its rows as failed; the next batch goes on.
    [Fact]
    public async Task Job_ABatchThatFails_CountsItsRowsAsFailed_AndTheNextGoesOn()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.FailingSaves.Add("N-5");
        var rows = Enumerable.Range(1, ProductSaveJob.BatchSize + 1).Select(x => (object)new { sku = $"N-{x}", name = $"Product {x}", category = "Printers" })
            .Append(new { sku = "V-5", name = "Variation 5", parent_sku = "N-5" })
            .ToArray();

        // Act
        var context = await RunJobAsync(data, rows);

        // Assert
        Assert.Equal((ProductSaveJob.BatchSize, 1), (Count(context.Result, "failed_count"), Count(context.Result, "created_count")));
        var failed = context.Result.GetProperty("failed").EnumerateArray().First();
        Assert.Equal("Its batch of rows could not be saved; send the same call again to finish the job.", GetText(failed, "reason"));
        Assert.Contains(data.Products, x => x.Code == $"N-{ProductSaveJob.BatchSize + 1}");
        // A variation in a later batch whose parent's batch failed is refused with its parent.
        Assert.Equal("Its parent, row 5 (SKU 'N-5'), was refused.", GetText(context.Result.GetProperty("refused")[0], "reason"));
        Assert.Equal(2, context.Reports.Count);
    }

    // A batch that fails counts the rows it refused once, as refused.
    [Fact]
    public async Task Job_ABatchThatFails_CountsTheRowsItRefusedOnce()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.FailingSaves.Add("N-1");
        object[] rows = [new { sku = "N-1", name = "Product 1", category = "Printers" }, new { sku = "BAD-1", category = "Printers" }];

        // Act
        var context = await RunJobAsync(data, rows);

        // Assert
        Assert.Equal((1, 1), (Count(context.Result, "refused_count"), Count(context.Result, "failed_count")));
        Assert.Equal("N-1", GetText(Assert.Single(context.Result.GetProperty("failed").EnumerateArray()), "sku"));
    }

    // A part after Catalog's that fails, such as the price, leaves the products Catalog saved: their rows count as created or
    // updated, saved only in part, each naming what was not saved; the parts after it are not applied. A row of which
    // nothing was saved, as it changes only its price, is failed.
    [Fact]
    public async Task Job_APartAfterCatalogsThatFails_CountsTheSavedProducts_AndNamesWhatWasNotSaved()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        var price = new SectionPart("price", fails: true);
        var stock = new SectionPart("stock");
        object[] rows =
        [
            new { sku = "NEW-1", name = "Inkjet 5", category = "Printers", price = new { list = 10m }, stock = new { list = 5m } },
            new { sku = "X-100", name = "Laser printer II", stock = new { list = 5m } },
            new { sku = "X-200", price = new { list = 20m } },
        ];
        var context = new TestJobContext();

        // Act
        await CreateJob<ProductSaveJob>(data, x => AddParts(x, price, stock)).Execute(Payload(rows), context, TestContext.Current.CancellationToken);

        // Assert
        Assert.Contains(data.Products, x => x.Code == "NEW-1");
        Assert.Equal("Laser printer II", data.GetProduct(LaserPrinter).Name);
        Assert.Empty(stock.Applied);
        var result = context.Result;
        Assert.Equal((1, 1, 0, 1, 2), (Count(result, "created_count"), Count(result, "updated_count"), Count(result, "refused_count"),
            Count(result, "failed_count"), Count(result, "partly_saved_count")));
        Assert.Equal(
        [
            "1 NEW-1: Its product is saved, but its price and stock could not be saved; send the same rows again to finish.",
            "2 X-100: Its product is saved, but its stock could not be saved; send the same rows again to finish.",
        ], GetNotes(result, "partly_saved"));
        Assert.Equal(["3 X-200: Its price could not be saved; send the same rows again to finish."], GetNotes(result, "failed"));
        Assert.Equal("3 of 3 rows: 1 created, 1 updated, 0 unchanged, 0 refused, 1 failed. Saved only in part: 2 of the created and updated rows; " +
            "the result names what each one misses.", Assert.Single(context.Reports).Message);
    }

    // images_missing lists only the images not found; any other warning about a row goes into warnings.
    [Fact]
    public async Task Job_ImagesNotFound_AreListedApartFromTheOtherWarnings()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Assets.Files[$"catalog/uploads/{StoreX}/NEW-1/front.jpg"] = [1, 2, 3];
        var stock = new SectionPart("stock", warning: "Its stock is kept in one center only");
        object[] rows = [new { sku = "NEW-1", name = "Inkjet 5", category = "Printers", images = new[] { "front.jpg", "back.jpg" }, stock = new { list = 5m } }];
        var context = new TestJobContext();

        // Act
        await CreateJob<ProductSaveJob>(data, x => AddParts(x, stock)).Execute(Payload(rows), context, TestContext.Current.CancellationToken);

        // Assert
        var result = context.Result;
        Assert.Equal((1, 1, 1), (Count(result, "images_linked_count"), Count(result, "images_missing_count"), Count(result, "warnings_count")));
        Assert.Equal(["1 NEW-1: Image 'back.jpg' was not uploaded for SKU 'NEW-1': upload it with upload_product_image, then save the row again."],
            GetNotes(result, "images_missing"));
        Assert.Equal(["1 NEW-1: Its stock is kept in one center only (NEW-1)"], GetNotes(result, "warnings"));
    }

    // A variation is saved after its parent, also when its row comes first; a variation of a refused parent is refused.
    [Fact]
    public async Task Job_AVariation_IsSavedWithItsParent_OrRefusedWithIt()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        object[] rows =
        [
            new { sku = "V-1", name = "Tee, black", parent_sku = "P-1" },
            new { sku = "P-1", name = "Tee", category = "Printers > Laser" },
            new { sku = "V-2", name = "Mug, red", parent_sku = "P-2" },
            new { sku = "P-2", category = "Printers" },
            new { sku = "V-3", name = "Tee, black, S", parent_sku = "V-1" },
            new { sku = "P-3", name = "Cap", category = "Printers > Laser", properties = new { weight = 5 } },
            new { sku = "V-4", name = "Cap, red", parent_sku = "P-3" },
        ];

        // Act
        var context = await RunJobAsync(data, rows);

        // Assert
        var parent = data.Products.Single(x => x.Code == "P-1");
        var variation = data.Products.Single(x => x.Code == "V-1");
        Assert.Equal((parent.Id, parent.CatalogId, parent.CategoryId), (variation.MainProductId, variation.CatalogId, variation.CategoryId));
        var refused = context.Result.GetProperty("refused").EnumerateArray().ToDictionary(x => GetText(x, "sku"), x => GetText(x, "reason"));
        Assert.Equal("Its parent, row 4 (SKU 'P-2'), was refused.", refused["V-2"]);
        Assert.Equal("Parent SKU 'V-1' is a variation itself: a variation's parent is a product.", refused["V-3"]);
        // P-3 is refused by its plan, after its variation was resolved.
        Assert.Equal("Its parent, row 6 (SKU 'P-3'), was refused.", refused["V-4"]);
    }

    // The images a row names are linked from the uploads of its SKU, in order; one not uploaded is named.
    [Fact]
    public async Task Job_LinksTheUploadedImages_AndNamesTheMissingOnes()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Assets.Files[$"catalog/uploads/{StoreX}/NEW-1/front.jpg"] = [1, 2, 3];
        data.Assets.Files[$"catalog/uploads/{StoreX}/X-100/side.jpg"] = [4, 5, 6];
        object[] rows =
        [
            new { sku = "NEW-1", name = "Inkjet 5", category = "Printers", images = new[] { "front.jpg", "back.jpg" } },
            new { sku = "X-100", images = new[] { "side.jpg" } },
        ];

        // Act
        var context = await RunJobAsync(data, rows);

        // Assert
        var image = Assert.Single(data.Products.Single(x => x.Code == "NEW-1").Images);
        Assert.Equal(($"catalog/uploads/{StoreX}/NEW-1/front.jpg", "front.jpg", "images", 0), (image.Url, image.Name, image.Group, image.SortOrder));
        // An existing product's images become the uploaded ones the row names.
        Assert.Equal("side.jpg", Assert.Single(data.GetProduct(LaserPrinter).Images).Name);
        Assert.Equal((2, 1), (Count(context.Result, "images_linked_count"), Count(context.Result, "images_missing_count")));
        Assert.Equal("Image 'back.jpg' was not uploaded for SKU 'NEW-1': upload it with upload_product_image, then save the row again.",
            GetText(context.Result.GetProperty("images_missing")[0], "reason"));
    }

    // An image linked already stays as it is, with its id and its texts: ItemService gives its Url as an absolute address
    // and keeps the stored path in RelativeUrl.
    [Fact]
    public async Task Job_AnImageLinkedAlready_StaysAsItIs()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        var path = $"catalog/uploads/{StoreX}/X-100/side.jpg";
        data.Assets.Files[path] = [4, 5, 6];
        data.GetProduct(LaserPrinter).Images =
        [
            new Image { Id = "image-1", Name = "side.jpg", Url = $"https://cdn.example.com/{path}", RelativeUrl = path, AltText = "Side view", Group = "images" },
        ];
        object[] rows = [new { sku = "X-100", name = "Laser printer II", images = new[] { "side.jpg" } }];

        // Act
        await RunJobAsync(data, rows);

        // Assert
        var image = Assert.Single(data.GetProduct(LaserPrinter).Images);
        Assert.Equal(("image-1", "Side view", path), (image.Id, image.AltText, image.RelativeUrl));
    }

    // The job does what the plan shows: an image the product links already, which the plan matches by name, stays as it is
    // wherever its file is, such as one linked in the back office; only a name the product does not link yet takes the file
    // uploaded for the SKU. The images keep the row's order.
    [Fact]
    public async Task Job_AnImageLinkedFromAnotherPath_StaysAsItIs()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        data.Assets.Files[$"catalog/uploads/{StoreX}/X-100/new.jpg"] = [1, 2, 3];
        data.GetProduct(LaserPrinter).Images =
        [
            new Image { Id = "image-1", Name = "side.jpg", Url = "https://cdn.example.com/catalog/X-100/side.jpg", RelativeUrl = "catalog/X-100/side.jpg", AltText = "Side view" },
        ];
        await using var harness = CreateHarness(data);
        object[] added = [new { sku = "X-100", images = new[] { "side.jpg", "new.jpg" } }];
        object[] renamed = [new { sku = "X-100", name = "Laser printer II", images = new[] { "side.jpg", "new.jpg" } }];

        // Act
        var dryRun = await SaveAsync(harness, ProductManager(), StoreX, added);
        var job = await RunJobAsync(data, added);
        await RunJobAsync(data, renamed);

        // Assert
        Assert.Equal(["images: side.jpg -> side.jpg, new.jpg"], GetRowChanges(dryRun.EnsureSucceeded().Json, "X-100"));
        Assert.Equal(0, Count(job.Result, "images_missing_count"));
        var images = data.GetProduct(LaserPrinter).Images;
        Assert.Equal(["side.jpg", "new.jpg"], images.Select(x => x.Name));
        Assert.Equal(("image-1", "Side view", "catalog/X-100/side.jpg", 0), (images[0].Id, images[0].AltText, images[0].RelativeUrl, images[0].SortOrder));
        Assert.Equal(($"catalog/uploads/{StoreX}/X-100/new.jpg", 1), (images[1].RelativeUrl, images[1].SortOrder));
        Assert.Equal("Laser printer II", data.GetProduct(LaserPrinter).Name);
    }

    [Fact]
    public async Task Job_AUserWhoIsGone_FailsTheJob()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        object[] rows = [new { sku = "X-100", name = "Laser printer II" }];

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RunJobAsync(data, rows));

        // Assert
        Assert.Equal("The user the change runs as no longer exists or is locked out.", exception.Message);
        Assert.Empty(data.Writes);
    }

    // A change another user approved saves only what its requester may save too: the row of a product in a catalog the
    // requester may not read is refused with the requester's reason, which names nothing of that catalog.
    [Fact]
    public async Task Job_ForAnotherRequester_SavesOnlyWhatTheRequesterMaySave()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager(), Requester = ProductManagerOf(CatalogX) };
        object[] rows = [new { sku = "X-100", name = "Laser printer II" }, new { sku = "LEAK-Y-100", name = "Drill II" }];

        // Act
        var context = await RunJobAsync(data, Payload(rows, StoreV, RequesterId));

        // Assert
        Assert.Equal(("Laser printer II", "LEAK-Y Drill"), (data.GetProduct(LaserPrinter).Name, data.GetProduct(Drill).Name));
        var refused = Assert.Single(context.Result.GetProperty("refused").EnumerateArray());
        Assert.Equal((2, "SKU 'LEAK-Y-100' is new: a new product needs category, its path as get_catalog_structure shows it, or its id."),
            (refused.GetProperty("row").GetInt32(), GetText(refused, "reason")));
        Assert.DoesNotContain(Marker, context.Result.GetRawText().Replace("LEAK-Y-100", string.Empty));
    }

    // A SKU the requester finds in another catalog than the user who runs the change is refused: the job saves no product the
    // requester did not name.
    [Fact]
    public async Task Job_ASkuTheRequesterFindsInAnotherCatalog_IsRefused()
    {
        // Arrange: X-100 is in X and in Y; the requester reads X, the user who runs the change Y
        var data = new CatalogToolsTestData { JobUser = ProductManagerOf(CatalogY), Requester = ProductManagerOf(CatalogX) };
        data.Products.Add(new CatalogProduct { Id = "y-dup", Code = "X-100", Name = "Duplicate", CatalogId = CatalogY, CategoryId = ToolsY, Properties = [] });

        // Act
        var context = await RunJobAsync(data, Payload([new { sku = "X-100", name = "Laser printer II" }], StoreV, RequesterId));

        // Assert
        Assert.Equal(("Laser printer", "Duplicate"), (data.GetProduct(LaserPrinter).Name, data.GetProduct("y-dup").Name));
        Assert.Equal("SKU 'X-100' names another product for the user who runs the change: a row names one product.",
            GetText(Assert.Single(context.Result.GetProperty("refused").EnumerateArray()), "reason"));
    }

    // The approved run of a change another user approved plans for its requester too: rows the requester may not save are
    // refused with the requester's reasons, and the job of the others carries the requester.
    [Fact]
    public async Task SaveProducts_ApprovedForAnotherRequester_PlansForTheRequesterToo()
    {
        // Arrange
        var data = new CatalogToolsTestData { Requester = ProductManagerOf(CatalogX) };
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", name = "Laser printer II" }, new { sku = "LEAK-Y-100", name = "Drill II" }];

        // Act
        var refused = await CallApprovedChangeAsync(harness, ProductManager(), Tool, new { store_id = StoreV, expected_count = 1, products = rows[1..] }, RequesterId);
        var queued = await CallApprovedChangeAsync(harness, ProductManager(), Tool, new { store_id = StoreV, expected_count = 2, products = rows }, RequesterId);

        // Assert
        Assert.Equal("Nothing to change: 1 row refused, the others change nothing. Row 1 (LEAK-Y-100): SKU 'LEAK-Y-100' is new: a new product needs " +
            "category, its path as get_catalog_structure shows it, or its id.", refused.Error);
        queued.EnsureSucceeded();
        var payload = Assert.IsType<ProductSaveJobPayload>(Assert.Single(data.Jobs.Jobs).Payload);
        Assert.Equal((ApprovedChangeId, RequesterId), (payload.PendingChangeId, payload.RequesterId));
        Assert.Empty(data.Writes);
    }

    // The job records its result before it reports progress, which the MCP module saves with the result recorded so far.
    [Fact]
    public async Task Job_RecordsTheResult_BeforeItReportsProgress()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        var rows = Enumerable.Range(1, ProductSaveJob.BatchSize + 1).Select(x => (object)new { sku = $"N-{x}", name = $"Product {x}", category = "Printers" }).ToArray();

        // Act
        var context = await RunJobAsync(data, rows);

        // Assert
        Assert.Equal([ProductSaveJob.BatchSize, ProductSaveJob.BatchSize + 1],
            context.ResultsAtReports.Select(x => x.ValueKind == JsonValueKind.Object ? Count(x, "created_count") : 0));
    }

    // A dictionary value is found by its alias, else by one of its localized values, ignoring case: an alias wins over
    // another value's localized value, and of several values the first in the dictionary's order.
    [Fact]
    public async Task SaveProducts_ADictionaryValue_IsFoundByItsAlias_ElseByALocalizedValue()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-color", "color", PropertyValueType.ShortText, dictionary: true));
        data.DictionaryItems.AddRange(
        [
            new PropertyDictionaryItem { Id = "c-black", PropertyId = "p-color", Alias = "Black", SortOrder = 0, LocalizedValues = [new PropertyDictionaryItemLocalizedValue { LanguageCode = "fr-FR", Value = "Noir" }] },
            new PropertyDictionaryItem { Id = "c-noir", PropertyId = "p-color", Alias = "Noir", SortOrder = 1 },
            new PropertyDictionaryItem { Id = "c-charcoal", PropertyId = "p-color", Alias = "Charcoal", SortOrder = 2, LocalizedValues = [new PropertyDictionaryItemLocalizedValue { LanguageCode = "en-US", Value = "Dark grey" }] },
            new PropertyDictionaryItem { Id = "c-graphite", PropertyId = "p-color", Alias = "Graphite", SortOrder = 3, LocalizedValues = [new PropertyDictionaryItemLocalizedValue { LanguageCode = "en-US", Value = "Dark Grey" }] },
        ]);
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", properties = new { color = "noir" } }, new { sku = "X-200", properties = new { color = "DARK GREY" } }];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal(["properties.color: -> Noir"], GetRowChanges(json, "X-100"));
        Assert.Equal(["properties.color: -> Charcoal"], GetRowChanges(json, "X-200"));
    }

    // Properties by name: converted to their type; a dictionary value by its alias, ignoring case.
    [Fact]
    public async Task SaveProducts_Properties_AreSetByNameAndType()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-ppm", "pages_per_minute", PropertyValueType.Integer));
        data.Properties.Add(CreateProperty("p-color", "color", PropertyValueType.ShortText, dictionary: true));
        data.DictionaryItems.Add(new PropertyDictionaryItem { Id = "c-black", PropertyId = "p-color", Alias = "Black" });
        data.DictionaryItems.Add(new PropertyDictionaryItem { Id = "c-white", PropertyId = "p-color", Alias = "White" });
        await using var harness = CreateHarness(data);
        object[] rows =
        [
            new { sku = "X-100", properties = new { Pages_Per_Minute = 40, color = "black" } },
            new { sku = "X-200", properties = new { pages_per_minute = "fast" } },
            new { sku = "NEW-9", name = "Scanner", category = "Printers", properties = new { color = "Pink" } },
            new { sku = "NEW-8", name = "Copier", category = "Printers", properties = new { weight = 5 } },
            new { sku = "NEW-10", name = "Duplexer", category = "Printers", properties = new { color = new[] { "Black", "White" } } },
        ];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal(["properties.pages_per_minute: -> 40", "properties.color: -> Black"], GetRowChanges(json, "X-100"));
        var refused = GetRefusals(json).Values.ToList();
        Assert.Equal("'fast' is not a value of property 'pages_per_minute', which takes a whole number.", refused[0]);
        Assert.Equal("'Pink' is not a value of property 'color'. Its values: Black, White.", refused[1]);
        Assert.StartsWith("Property 'weight' is not one of this product's", refused[2]);
        Assert.Equal("Property 'color' takes one value; 2 were given.", refused[3]);
    }

    // A number is compared by its value: the database keeps 10.5 as 10.5000, so the same value sent again changes nothing.
    [Fact]
    public async Task SaveProducts_ANumberOfTheSameValue_ChangesNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-weight", "weight", PropertyValueType.Number));
        data.PropertyValues.Add(new TestPropertyValue { ItemId = LaserPrinter, Name = "weight", Value = 10.5000m });
        await using var harness = CreateHarness(data);

        // Act
        var same = await SaveAsync(harness, ProductManager(), StoreX, [new { sku = "X-100", properties = new { weight = 10.5m } }]);
        var changed = await SaveAsync(harness, ProductManager(), StoreX, [new { sku = "X-100", properties = new { weight = 11 } }]);

        // Assert
        Assert.Equal("Nothing to change: the products already have what the rows give.", same.Error);
        Assert.Equal(["properties.weight: 10.5000 -> 11"], GetRowChanges(changed.EnsureSucceeded().Json, "X-100"));
    }

    // A number a value cannot hold refuses its row only.
    [Fact]
    public async Task SaveProducts_ANumberOutsideTheRangeOfAValue_RefusesItsRowOnly()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-weight", "weight", PropertyValueType.Number));
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", properties = new { weight = 1e30 } }, new { sku = "X-200", name = "Old printer II" }];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("'1E+30' is not a value of property 'weight', which takes a number.", GetRefusals(json)[1]);
        Assert.Equal(1, json.GetProperty("update_count").GetInt32());
    }

    // A row the save would refuse, by the validators ItemService checks a product with, is refused in the plan with their
    // messages, before the approval: the other rows are planned, and no batch of the job fails on it.
    [Fact]
    public async Task SaveProducts_ARowTheSaveWouldRefuse_IsRefusedInThePlan()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-part", "part_code", PropertyValueType.ShortText, regExp: "^[0-9]+$"));
        await using var harness = CreateHarness(data);
        var longSku = new string('N', 65);
        object[] rows =
        [
            new { sku = "NEW-1", name = "Inkjet 5", category = "Printers" },
            new { sku = "N&2", name = "Ampersand", category = "Printers" },
            new { sku = longSku, name = "Long SKU", category = "Printers" },
            new { sku = "X-100", name = new string('n', 1025) },
            new { sku = "X-200", properties = new { part_code = "A-12" } },
        ];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal(["NEW-1: -> created: Inkjet 5", "NEW-1 category: -> Printers", "NEW-1 name: -> Inkjet 5"], GetChanges(json));
        Assert.Equal(4, json.GetProperty("refused_count").GetInt32());
        var refused = GetRefusals(json);
        Assert.Equal("SKU 'N&2' cannot be saved: product code contains illegal chars.", refused[2]);
        Assert.Equal($"SKU '{longSku}' cannot be saved: The length of 'Code' must be 64 characters or fewer. You entered 65 characters.", refused[3]);
        Assert.Equal("SKU 'X-100' cannot be saved: The length of 'Name' must be 1024 characters or fewer. You entered 1025 characters.", refused[4]);
        Assert.Equal("SKU 'X-200' cannot be saved: 'part_code' is not in the correct format.", refused[5]);
        Assert.Empty(data.Writes);
    }

    // The plan checks with the validators the platform registers: a solution's own validator, registered in their place,
    // checks the rows too.
    [Fact]
    public async Task SaveProducts_ASolutionsOwnValidator_ChecksTheRows()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => x.AddSingleton<AbstractValidator<CatalogProduct>, VendorRequiredValidator>());

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, [new { sku = "NEW-1", name = "Inkjet 5", category = "Printers" }]);

        // Assert
        Assert.Equal("Nothing to change: 1 row refused, the others change nothing. Row 1 (NEW-1): SKU 'NEW-1' cannot be saved: A product needs a vendor.",
            result.Error);
    }

    // The part saves only a new product and one the row changes: a product saved before with what the validators refuse now
    // is not refused for it when the row changes nothing of it, or only another part's section; a row that changes it is.
    [Fact]
    public async Task SaveProducts_AnOldBreachOfAProductTheRowDoesNotChange_RefusesNothing()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(new CatalogProduct { Id = "x-old", Code = "OLD&1", Name = "Old SKU", CatalogId = CatalogX, CategoryId = PrintersX, Properties = [] });
        await using var harness = CreateHarness(data, x => x.AddProductSetupPart<TestPricePart>());
        var pricing = McpTestUser.Create("pricing").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update", "pricing:update"]);

        // Act
        var unchanged = await SaveAsync(harness, pricing, StoreX, [new { sku = "X-100", name = "Laser printer II" }, new { sku = "OLD&1", name = "Old SKU" }]);
        var priceOnly = await SaveAsync(harness, pricing, StoreX, [new { sku = "OLD&1", price = new { list = 5m } }]);
        var changed = await SaveAsync(harness, pricing, StoreX, [new { sku = "OLD&1", name = "Old SKU II" }]);

        // Assert
        var json = unchanged.EnsureSucceeded().Json;
        Assert.Equal((1, 0), (json.GetProperty("unchanged_count").GetInt32(), json.GetProperty("refused_count").GetInt32()));
        Assert.Equal(["price.list: -> 5"], GetRowChanges(priceOnly.EnsureSucceeded().Json, "OLD&1"));
        Assert.Equal("Nothing to change: 1 row refused, the others change nothing. Row 1 (OLD&1): SKU 'OLD&1' cannot be saved: product code contains " +
            "illegal chars.", changed.Error);
    }

    // The table shows what each row does: a new product created with its name, cut after 55 characters; an existing one
    // updated, with its name before the row renames it and the fields the row changes.
    [Fact]
    public async Task SaveProducts_TheTable_ShowsWhatEachRowDoes()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var longName = string.Concat(Enumerable.Repeat("Wide format inkjet ", 4))[..56];
        object[] rows =
        [
            new { sku = "NEW-1", name = longName, category = "Printers" },
            new { sku = "X-100", name = "Laser printer II", gtin = "0012345678905" },
        ];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        Assert.Equal(
        [
            $"NEW-1: -> created: {longName[..50]}...", "NEW-1 category: -> Printers", $"NEW-1 name: -> {longName[..50]}...",
            "X-100: Laser printer -> updated: name, gtin", "X-100 name: Laser printer -> Laser printer II", "X-100 gtin: -> 0012345678905",
        ], GetChanges(result.EnsureSucceeded().Json));
    }

    // A call of more than 30 rows shows 20 of its products in the table, picked by their SKUs and listed in the call's order,
    // and says so; the field changes of the first 3 of them are detailed.
    [Fact]
    public async Task SaveProducts_ACallOfMoreThan30Rows_ShowsTheExamplesOf20()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var rows = Enumerable.Range(1, 31).Reverse().Select(x => (object)new { sku = $"N-{x:000}", name = $"New {x:000}", category = "Printers" }).ToArray();

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        var expected = "N-029 N-028 N-027 N-024 N-023 N-022 N-021 N-020 N-019 N-018 N-017 N-015 N-013 N-012 N-010 N-009 N-007 N-004 N-002 N-001".Split(' ');
        // The first 3 examples list their fields under their lines.
        var fields = expected.Take(3).SelectMany(x => new[] { x, $"{x} category", $"{x} name" }).Concat(expected.Skip(3));
        Assert.Equal(fields, json.GetProperty("changes").EnumerateArray().Select(x => GetText(x, "field")));
        Assert.Equal(
        [
            "Creates 31 products. By category: Printers 31.",
            "The table shows 20 examples of the 31 products; every one is in the arguments, which an approver sees whole in Agent approvals.",
        ], GetTexts(json, "warnings"));
    }

    // A change records texts whole: a description or a property value that differs from the saved one only after its first
    // 100 characters is a change, saved by the job. The preview cuts both texts.
    [Fact]
    public async Task SaveProducts_ALongTextThatDiffersAfterItsStart_IsAChange()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        var start = "Fast duplex printing for busy offices, with an engine of 40 pages a minute, a touch screen, Wi-Fi and a tray of ";
        data.GetProduct(LaserPrinter).Reviews[0].Content = $"{start}250 sheets.";
        data.Properties.Add(CreateProperty("p-notes", "notes", PropertyValueType.ShortText));
        data.PropertyValues.Add(new TestPropertyValue { ItemId = LaserPrinter, Name = "notes", Value = $"{start}250 sheets." });
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", description = $"{start}500 sheets.", properties = new { notes = $"{start}500 sheets." } }];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);
        await RunJobAsync(data, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("X-100: Laser printer -> updated: description (en-US), properties.notes", GetChanges(json)[0]);
        var cut = $"{start[..50]}...";
        Assert.Equal([$"description (en-US): {cut} -> {cut}", $"properties.notes: {cut} -> {cut}"], GetRowChanges(json, "X-100"));
        Assert.Equal($"{start}500 sheets.", Assert.Single(data.GetProduct(LaserPrinter).Reviews, x => x.LanguageCode == "en-US").Content);
    }

    // A new variation counts in its parent's category: a row of the call, or a product of the store, read for it.
    [Fact]
    public async Task SaveProducts_ANewVariation_CountsInItsParentsCategory()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] rows =
        [
            new { sku = "P-1", name = "Inkjet 5", category = "Printers" },
            new { sku = "V-1", name = "Inkjet 5, blue", parent_sku = "P-1" },
            new { sku = "V-2", name = "Laser printer, red", parent_sku = "X-100" },
        ];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        Assert.Equal("Creates 3 products. By category: Printers 2, Printers > Laser 1.", GetText(result.EnsureSucceeded().Json, "summary"));
    }

    // Up to 30 refused rows are named in the warnings; of more, the first 20, and the job's result counts and lists them all.
    // The answer of a call that changes nothing names them the same way.
    [Theory]
    [InlineData(30, 30, "30 rows refused: approval saves the others.")]
    [InlineData(31, 20, "31 rows refused: approval saves the others. The first 20 are named; the job's result counts and lists them all, and " +
        "get_job_status shows a long list shortened, its first 20 with the count.")]
    public async Task SaveProducts_RefusedRows_AreNamedUpTo30(int count, int named, string header)
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var refused = Enumerable.Range(1, count).Select(x => (object)new { sku = $"NEW-{x:00}", name = "No category" }).ToArray();

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, [new { sku = "X-100", name = "Laser printer II" }, .. refused]);
        var nothing = await SaveAsync(harness, ProductManager(), StoreX, refused);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Contains(header, GetTexts(json, "warnings"));
        Assert.Equal(Enumerable.Range(2, named), GetRefusals(json).Keys);
        Assert.Equal(named, nothing.Error.Split("Row ").Length - 1);
        Assert.Equal(count > named, nothing.Error.Contains($"And {count - named} more refused rows."));
    }

    // An updated product's cell names up to 4 changed fields; of more, the first 3 and how many others, a count of
    // thousands with its separator, so that the table stays as narrow when rows set hundreds of fields. Under its cell
    // the table lists up to 30 changes; of more, the first 20 and a note that counts them all.
    [Theory]
    [InlineData(4, "properties.note_01, properties.note_02, properties.note_03, properties.note_04", 4, null)]
    [InlineData(5, "properties.note_01, properties.note_02, properties.note_03 and 2 more", 5, null)]
    [InlineData(30, "properties.note_01, properties.note_02, properties.note_03 and 27 more", 30, null)]
    [InlineData(31, "properties.note_01, properties.note_02, properties.note_03 and 28 more", 20, "31")]
    [InlineData(1004, "properties.note_01, properties.note_02, properties.note_03 and 1,001 more", 20, "1,004")]
    public async Task SaveProducts_AnUpdate_NamesItsFirstFields(int count, string named, int listed, string total)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var names = Enumerable.Range(1, count).Select(x => $"note_{x:00}").ToList();
        data.Properties.AddRange(names.Select(x => CreateProperty($"p-{x}", x, PropertyValueType.ShortText)));
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", properties = names.ToDictionary(x => x, x => x) }];

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        var changes = GetChanges(json);
        Assert.Equal($"X-100: Laser printer -> updated: {named}", changes[0]);
        Assert.Equal(names.Take(listed).Select(x => $"properties.{x}: -> {x}"), GetRowChanges(json, "X-100"));
        Assert.Equal(1 + listed, changes.Count);
        string[] notes = total == null
            ? []
            : [$"The table shows 20 of the {total} changes of X-100; every one is in the arguments, which an approver sees whole in Agent approvals."];
        Assert.Equal(notes, GetTexts(json, "warnings").Where(x => x.StartsWith("The table shows", StringComparison.Ordinal)));
    }

    // The parts' warnings follow the refused rows: up to 30 of them, else the first 20 and how many others.
    [Theory]
    [InlineData(30, 30)]
    [InlineData(31, 20)]
    public async Task SaveProducts_ThePartsWarnings_AreNamedUpTo30(int count, int named)
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => x.AddProductSetupPart<NotePart>());
        var rows = Enumerable.Range(1, count).Select(x => (object)new { sku = $"N-{x:000}", name = $"New {x:000}", category = "Printers" }).ToArray();

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, rows);

        // Assert
        var warnings = GetTexts(result.EnsureSucceeded().Json, "warnings");
        Assert.Equal(Enumerable.Range(1, named).Select(x => $"Note for N-{x:000}."), warnings.Where(x => x.StartsWith("Note for ", StringComparison.Ordinal)));
        Assert.Equal(count > named, warnings.Contains($"And {count - named} more warnings."));
    }

    // A value that is not one of a dictionary property's is refused with its values: up to 30, else 20 and how many others,
    // a count of thousands with its separator.
    [Theory]
    [InlineData(30, "v01, v02, v03, v04, v05, v06, v07, v08, v09, v10, v11, v12, v13, v14, v15, v16, v17, v18, v19, v20, v21, v22, v23, v24, " +
        "v25, v26, v27, v28, v29, v30.")]
    [InlineData(31, "v01, v02, v03, v04, v05, v06, v07, v08, v09, v10, v11, v12, v13, v14, v15, v16, v17, v18, v19, v20 and 11 more.")]
    [InlineData(1021, "v01, v02, v03, v04, v05, v06, v07, v08, v09, v10, v11, v12, v13, v14, v15, v16, v17, v18, v19, v20 and 1,001 more.")]
    public async Task SaveProducts_AValueOutsideTheDictionary_ListsUpTo30Values(int count, string values)
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Properties.Add(CreateProperty("p-shade", "shade", PropertyValueType.ShortText, dictionary: true));
        data.DictionaryItems.AddRange(Enumerable.Range(1, count).Select(x => new PropertyDictionaryItem { Id = $"s-{x}", PropertyId = "p-shade", Alias = $"v{x:00}" }));
        await using var harness = CreateHarness(data);

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, [new { sku = "X-100", properties = new { shade = "Pink" } }]);

        // Assert
        Assert.Contains($"'Pink' is not a value of property 'shade'. Its values: {values}", result.Error);
    }

    // description is the store's default language; an empty text removes the description; vendor cleared by an empty text.
    [Fact]
    public async Task Job_TextsAreSetOrClearedByAnEmptyText()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        await RunJobAsync(data, [new { sku = "X-100", description = "Fast duplex printing.", vendor = "HP" }]);
        var described = data.GetProduct(LaserPrinter);
        Assert.Equal("Fast duplex printing.", Assert.Single(described.Reviews, x => x.LanguageCode == "en-US").Content);
        Assert.Equal("HP", described.Vendor);

        // Act
        var context = await RunJobAsync(data, [new { sku = "X-100", description = "", vendor = "" }]);

        // Assert
        var product = data.GetProduct(LaserPrinter);
        Assert.DoesNotContain(product.Reviews, x => x.LanguageCode == "en-US");
        Assert.Null(product.Vendor);
        Assert.Equal(1, Count(context.Result, "updated_count"));
    }

    // A description changes the one the storefront shows in its language, in place: the FullReview, else the one there is.
    // A product without one gets one of the installation's first review type: the saved list's, else the built-in list's.
    [Theory]
    [InlineData("QuickReview:Quick.|FullReview:Full.", null, "Full.", "FullReview:New.|QuickReview:Quick.")]
    [InlineData("QuickReview:Quick.", null, "Quick.", "QuickReview:New.")]
    [InlineData("", null, "", "QuickReview:New.")]
    [InlineData("", "FullReview,QuickReview", "", "FullReview:New.")]
    public async Task SaveProducts_ADescription_ChangesTheOneTheStorefrontShows_OrAddsOneOfTheFirstReviewType(string reviews, string savedTypes, string from,
        string saved)
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager(), ReviewTypes = savedTypes?.Split(',') };
        data.GetProduct(LaserPrinter).Reviews = reviews.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => new EditorialReview { LanguageCode = "en-US", ReviewType = x.Split(':')[0], Content = x.Split(':')[1] })
            .ToList();
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", description = "New." }];

        // Act
        var dryRun = await SaveAsync(harness, ProductManager(), StoreX, rows);
        await RunJobAsync(data, rows);

        // Assert
        Assert.Equal([$"description (en-US): {from} -> New.".Replace(":  ->", ": ->")], GetRowChanges(dryRun.EnsureSucceeded().Json, "X-100"));
        Assert.Equal(saved, string.Join("|", data.GetProduct(LaserPrinter).Reviews.Select(x => $"{x.ReviewType}:{x.Content}").Order()));
    }

    // When the storefront would show another description in the language than a row leaves, the preview says so: one
    // without a language of the type it shows first, or another one of the language that a removal leaves.
    [Theory]
    [InlineData("FullReview:Full.|QuickReview:Quick.", "",
        "SKU 'X-100': in en-US the storefront goes on showing its QuickReview description after this row removes one; the back office removes that one.")]
    [InlineData("FullReview:For every language.:", "New.",
        "SKU 'X-100': in en-US the storefront shows its FullReview description without a language instead of the one this row sets; the back office changes that one.")]
    [InlineData("FullReview:Full.", "New.", null)]
    public async Task SaveProducts_ADescriptionTheStorefrontWouldNotShow_IsWarnedAbout(string reviews, string description, string warning)
    {
        // Arrange: a review "type:content:" has no language
        var data = new CatalogToolsTestData();
        data.GetProduct(LaserPrinter).Reviews = reviews.Split('|')
            .Select(x => x.Split(':'))
            .Select(x => new EditorialReview { ReviewType = x[0], Content = x[1], LanguageCode = x.Length > 2 ? null : "en-US" })
            .ToList();
        await using var harness = CreateHarness(data);

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, [new { sku = "X-100", description }]);

        // Assert
        var warnings = GetTexts(result.EnsureSucceeded().Json, "warnings").Where(x => x.Contains("storefront", StringComparison.Ordinal)).ToList();
        Assert.Equal(warning == null ? [] : [warning], warnings);
    }

    // A new category moves the product within its catalog, as the REST move does.
    [Fact]
    public async Task Job_ANewCategory_MovesTheProduct()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };

        // Act
        await RunJobAsync(data, [new { sku = "X-200", category = "Printers > Laser" }]);

        // Assert
        Assert.Equal(LaserX, data.GetProduct(OldPrinter).CategoryId);
    }

    // A moved product's category before the move is the path get_product shows: in the store's catalog, as the new one's.
    [Fact]
    public async Task SaveProducts_AMove_ShowsBothPathsInTheStoresCatalog()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreV, [new { sku = "X-200", category = "Office > Printers > Laser" }]);

        // Assert
        Assert.Equal(["category: Office > Printers -> Office > Printers > Laser"], GetRowChanges(result.EnsureSucceeded().Json, "X-200"));
    }

    // One rule with the catalog tree: a user who may not read V's categories sees no name of them in the preview. The paths
    // in V go through V's own Office, so the counts and a moved product's path before the move are the ones in X; X's Laser,
    // linked into V's root here, is the move's target.
    [Fact]
    public async Task SaveProducts_TheStoresVirtualCatalogTheUserMayNotRead_IsNamedInNoPathOfThePreview()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.CategoryLinks.Add(new CategoryLink { ListEntryId = LaserX, ListEntryType = nameof(Category), CatalogId = CatalogV });
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "X-100", name = "Laser printer II" }, new { sku = "X-200", category = "Laser" }];

        // Act
        var result = await SaveAsync(harness, ProductManagerOf(CatalogX), StoreV, rows);

        // Assert
        var json = result.EnsureSucceeded().Json;
        Assert.Equal("Updates 2 products. By category: Laser 1, Printers > Laser 1.", GetText(json, "summary"));
        Assert.Equal(["category: Printers -> Laser"], GetRowChanges(json, "X-200"));
        Assert.DoesNotContain("Office >", json.GetRawText());
    }

    // A category found by its id shows the path the user may read, by the rule of a product's path: X's Laser is in V under
    // V's own Office, so a user who may not read V's categories moves the product to the path in X, and sees no name of V
    // in the move or in the counts; with catalog:categories:read on V too, the path in the store's catalog.
    [Fact]
    public async Task SaveProducts_ACategoryFoundByItsId_ShowsThePathTheUserMayRead()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] rows = [new { sku = "X-200", category = LaserX }];
        var readerOfV = ProductManagerOf(CatalogX).WithScopedPermission("catalog:categories:read", CatalogScope, CatalogV);

        // Act
        var managerOfX = await SaveAsync(harness, ProductManagerOf(CatalogX), StoreV, rows);
        var withV = await SaveAsync(harness, readerOfV, StoreV, rows);

        // Assert
        var json = managerOfX.EnsureSucceeded().Json;
        Assert.Equal("Updates 1 product. By category: Printers > Laser 1.", GetText(json, "summary"));
        Assert.Equal(["category: Printers -> Printers > Laser"], GetRowChanges(json, "X-200"));
        Assert.DoesNotContain("Office >", json.GetRawText());
        var withVJson = withV.EnsureSucceeded().Json;
        Assert.Equal("Updates 1 product. By category: Office > Printers > Laser 1.", GetText(withVJson, "summary"));
        Assert.Equal(["category: Office > Printers -> Office > Printers > Laser"], GetRowChanges(withVJson, "X-200"));
    }

    // An existing product keeps its parent: that changes in the back office.
    [Fact]
    public async Task SaveProducts_ANewParentOfAnExistingProduct_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var result = await SaveAsync(harness, ProductManager(), StoreX, [new { sku = "X-100", parent_sku = "X-200" }]);

        // Assert
        Assert.Contains("SKU 'X-100' is a product: its parent changes in the back office.", result.Error);
    }

    // In a virtual catalog, an own category takes the one physical category linked into it that the user may read. The
    // user reads V's own categories (step 1 hides them otherwise) and X, not Y.
    [Fact]
    public async Task SaveProducts_AnOwnCategoryOfAVirtualCatalog_TakesTheCategoryLinkedIntoIt()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        object[] rows = [new { sku = "NEW-V", name = "Desk lamp", category = "Office" }];
        var managerOfX = ProductManagerOf(CatalogX);
        foreach (var permission in CatalogReadPermissions)
        {
            managerOfX.WithScopedPermission(permission, CatalogScope, CatalogV);
        }

        // Act
        var builderOfX = await SaveAsync(harness, managerOfX, StoreV, rows);
        var everyCatalog = await SaveAsync(harness, ProductManager(), StoreV, rows);

        // Assert
        var json = builderOfX.EnsureSucceeded().Json;
        Assert.Equal(["category: -> Office > Printers", "name: -> Desk lamp"], GetRowChanges(json, "NEW-V"));
        Assert.DoesNotContain(Marker, json.GetRawText());
        Assert.Contains("Several categories are linked into 'Office'", everyCatalog.Error);
    }

    // An own category that several categories are linked into is refused: the dry run names them; the job runs as the
    // approver, who may read catalogs the requester may not, and its result, kept for the requester, counts them.
    [Fact]
    public async Task SaveProducts_AnOwnCategorySeveralCategoriesAreLinkedInto_IsRefused()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager() };
        await using var harness = CreateHarness(data);
        object[] rows = [new { sku = "NEW-V", name = "Desk lamp", category = "Office" }];

        // Act
        var dryRun = await SaveAsync(harness, ProductManager(), StoreV, rows);
        var job = await RunJobAsync(data, new ProductSaveJobPayload { StoreId = StoreV, UserId = JobUserId, Products = [JsonSerializer.SerializeToElement(rows[0])] });

        // Assert
        Assert.Contains("Several categories are linked into 'Office': 'Office > LEAK-Y Tools', 'Office > Printers'. Give the path of one of them.", dryRun.Error);
        Assert.Equal("2 categories are linked into 'Office'. Give the path of one of them.", GetText(job.Result.GetProperty("refused")[0], "reason"));
        Assert.DoesNotContain(Marker, job.Result.GetRawText());
    }

    // A row's product permission is checked on its own catalog.
    [Fact]
    public async Task SaveProducts_WithoutTheProductPermissionOfTheCatalog_IsRefused()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());
        var user = McpTestUser.Create("reader-of-x").WithPermissions("catalog:access", "store:read");
        foreach (var permission in CatalogReadPermissions)
        {
            user.WithScopedPermission(permission, CatalogScope, CatalogX);
        }

        user.WithScopedPermission("catalog:update", CatalogScope, CatalogY);

        // Act
        var result = await SaveAsync(harness, user, StoreX, [new { sku = "X-100", name = "Laser printer II" }]);

        // Assert
        Assert.Contains("Your catalog:products:update permission does not cover the catalog of SKU 'X-100'.", result.Error);
    }

    // Another part's section is read into its type, planned after Catalog's part, checked for its module's permission
    // granted globally, and applied after the products are saved.
    [Fact]
    public async Task SaveProducts_AnotherPartsSection_IsPlannedCheckedAndApplied()
    {
        // Arrange
        TestPricePart.Applied.Clear();
        TestPricePart.Planned.Clear();
        var data = new CatalogToolsTestData { JobUser = McpTestUser.Create("pricing").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions,
            "catalog:update", "catalog:products:create", "pricing:update"]) };
        await using var harness = CreateHarness(data, x => x.AddProductSetupPart<TestPricePart>());
        object[] rows = [new { sku = "NEW-1", name = "Inkjet 5", category = "Printers", price = new { list = 99.5m } }];
        // NEW-X is refused before the parts plan; X-100 has no price section.
        object[] plannedRows = [rows[0], new { sku = "NEW-X", category = "Printers", price = new { list = 1m } }];
        object[] jobRows = [rows[0], new { sku = "X-100", name = "Laser printer II" }];

        // Act
        var withoutPricing = await SaveAsync(harness, ProductManager(), StoreX, rows);
        var unknownField = await SaveAsync(harness, data.JobUser, StoreX, [new { sku = "X-100", price = new { colour = "red" } }]);
        var wrongType = await SaveAsync(harness, data.JobUser, StoreX, [new { sku = "X-100", price = 99.5m }]);
        var planned = await SaveAsync(harness, data.JobUser, StoreX, plannedRows);
        var job = CreateJob<ProductSaveJob>(data, x => x.AddProductSetupPart<TestPricePart>());
        await job.Execute(Payload(jobRows), new TestJobContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Contains("The price of SKU 'NEW-1' needs pricing:update, granted for every store: you do not have it.", withoutPricing.Error);
        // A section that cannot be read is refused with the shape its part gives it; Catalog's own fields are not (row 5 above).
        Assert.Contains("'price.colour' is not a field of a product row. price: The product's list price: { \"list\": 99.50 }.", unknownField.Error);
        Assert.Contains("'price' has a value of the wrong type. price: The product's list price: { \"list\": 99.50 }.", wrongType.Error);
        Assert.Equal(["category: -> Printers", "name: -> Inkjet 5", "price.list: -> 99.5"], GetRowChanges(planned.EnsureSucceeded().Json, "NEW-1"));
        Assert.DoesNotContain("NEW-X", TestPricePart.Planned);
        var applied = Assert.Single(TestPricePart.Applied);
        Assert.Equal(data.Products.Single(x => x.Code == "NEW-1").Id, applied.ProductId);
    }

    // A field of another part's section whose name holds a quote is named whole in the refusal, though the error quotes it.
    [Fact]
    public async Task SaveProducts_ASectionFieldWhoseNameHoldsAQuote_IsNamedWhole()
    {
        // Arrange
        var user = McpTestUser.Create("pricing").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update", "pricing:update"]);
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => x.AddProductSetupPart<TestPricePart>());
        object[] rows = [new { sku = "X-100", price = new Dictionary<string, string> { ["co'lour"] = "red" } }];

        // Act
        var result = await SaveAsync(harness, user, StoreX, rows);

        // Assert
        Assert.Contains("co'lour' is not a field of a product row. price: The product's list price", result.Error);
    }

    private static Task<McpToolCallResult> SaveAsync(McpToolHarness harness, ClaimsPrincipal user, string storeId, object[] rows, bool dryRun = true)
    {
        var arguments = new { store_id = storeId, expected_count = rows.Length, products = rows, dryRun };

        return dryRun
            ? CallAsync(harness, user, Tool, arguments)
            : harness.CallAsync(user, Tool, arguments, new McpToolCallOptions { AsApprovedChange = true }, TestContext.Current.CancellationToken);
    }

    private static ProductSaveJobPayload Payload(object[] rows, string storeId = StoreX, string requesterId = null)
    {
        return new ProductSaveJobPayload
        {
            StoreId = storeId,
            UserId = JobUserId,
            RequesterId = requesterId,
            Products = rows.Select(x => JsonSerializer.SerializeToElement(x)).ToList(),
        };
    }

    private static Task<TestJobContext> RunJobAsync(CatalogToolsTestData data, object[] rows)
    {
        return RunJobAsync(data, Payload(rows));
    }

    private static async Task<TestJobContext> RunJobAsync(CatalogToolsTestData data, ProductSaveJobPayload payload)
    {
        var context = new TestJobContext();
        await CreateJob<ProductSaveJob>(data).Execute(payload, context, TestContext.Current.CancellationToken);

        return context;
    }

    // regExp: the rule its values must match, linked to the property as PropertyService loads a rule.
    private static Property CreateProperty(string id, string name, PropertyValueType valueType, bool dictionary = false, string regExp = null)
    {
        var property = new Property
        {
            Id = id,
            Name = name,
            CatalogId = CatalogX,
            CategoryId = PrintersX,
            Type = PropertyType.Product,
            ValueType = valueType,
            Dictionary = dictionary,
            DisplayNames = [],
        };

        if (regExp != null)
        {
            property.ValidationRules = [new PropertyValidationRule { RegExp = regExp, PropertyId = id, Property = property }];
        }

        return property;
    }

    // The refused rows the warnings name, by row: "Row 3 (NEW-3): <reason>".
    private static Dictionary<int, string> GetRefusals(JsonElement preview)
    {
        return GetTexts(preview, "warnings")
            .Where(x => x.StartsWith("Row ", StringComparison.Ordinal))
            .ToDictionary(x => int.Parse(x[4..x.IndexOfAny([' ', ':'], 4)], System.Globalization.CultureInfo.InvariantCulture),
                x => x[(x.IndexOf(": ", StringComparison.Ordinal) + 2)..]);
    }

    private static List<string> GetTexts(JsonElement element, string name)
    {
        return element.GetProperty(name).EnumerateArray().Select(x => x.GetString()).ToList();
    }

    private static List<string> GetChanges(JsonElement json)
    {
        return json.GetProperty("changes").EnumerateArray()
            .Select(x => $"{GetText(x, "field")}: {GetValue(x, "from")} -> {GetValue(x, "to")}".Replace(":  ->", ": ->"))
            .ToList();
    }

    // The lines of a detailed row, under its example's line: "<SKU> <field>", read without the SKU.
    private static List<string> GetRowChanges(JsonElement json, string sku)
    {
        return GetChanges(json).Where(x => x.StartsWith($"{sku} ", StringComparison.Ordinal)).Select(x => x[(sku.Length + 1)..]).ToList();
    }

    private static string GetValue(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) ? (value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()) : string.Empty;
    }

    private static string GetText(JsonElement element, string name)
    {
        return element.GetProperty(name).GetString();
    }

    private static int Count(JsonElement element, string name)
    {
        return element.GetProperty(name).GetInt32();
    }

    // The notes of a list of a job's result: "3 X-200: <reason>".
    private static List<string> GetNotes(JsonElement result, string name)
    {
        return result.GetProperty(name).EnumerateArray().Select(x => $"{x.GetProperty("row").GetInt32()} {GetText(x, "sku")}: {GetText(x, "reason")}").ToList();
    }

    private static void AddParts(IServiceCollection services, params IProductSetupPart[] parts)
    {
        foreach (var part in parts)
        {
            services.AddSingleton(part);
        }
    }

    // A solution's product validator, which asks for a vendor.
    private sealed class VendorRequiredValidator : AbstractValidator<CatalogProduct>
    {
        public VendorRequiredValidator()
        {
            RuleFor(x => x.Vendor).NotEmpty().WithMessage("A product needs a vendor.");
        }
    }

    // Another module's part, as Pricing's or Inventory's: it plans a change of each row that has its section; applying
    // records the rows, warns about each one when given a warning, or fails.
    private sealed class SectionPart(string name, bool fails = false, string warning = null) : IProductSetupSection
    {
        public List<string> Applied { get; } = [];

        public string Name => name;

        public string Title => $"{char.ToUpperInvariant(name[0])}{name[1..]}";

        public McpSetupPermissions Permissions { get; } = new();

        public Type SectionType => typeof(TestPriceSection);

        public Task<IList<McpSetupPartPlan>> PlanAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
        {
            IList<McpSetupPartPlan> plans = rows
                .Select(x => x.GetSection(Name) is TestPriceSection section ? new McpSetupPartPlan().AddChange($"{Name}.list", null, section.List) : new McpSetupPartPlan())
                .ToList();

            return Task.FromResult(plans);
        }

        public Task ApplyAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
        {
            if (fails)
            {
                throw new InvalidOperationException($"The {name} service is not reachable.");
            }

            foreach (var row in rows)
            {
                Applied.Add(row.Sku);

                if (warning != null)
                {
                    row.Warnings.Add($"{warning} ({row.Sku})");
                }
            }

            return Task.CompletedTask;
        }
    }

    // A part that plans no change and notes something of every row it plans.
    private sealed class NotePart : IProductSetupSection
    {
        public string Name => "note";

        public string Title => "Note";

        public McpSetupPermissions Permissions { get; } = new();

        public Type SectionType => typeof(TestPriceSection);

        public Task<IList<McpSetupPartPlan>> PlanAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
        {
            IList<McpSetupPartPlan> plans = rows.Select(x => new McpSetupPartPlan { Warnings = [$"Note for {x.Sku}."] }).ToList();

            return Task.FromResult(plans);
        }

        public Task ApplyAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
        {
            return Task.CompletedTask;
        }
    }
}
