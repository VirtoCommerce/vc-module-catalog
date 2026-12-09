using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.Repositories;
using VirtoCommerce.CatalogModule.MCP.Jobs;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.MCP.Testing;
using VirtoCommerce.SearchModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Model;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// A tool call, or a job run, works out each store's catalogs once (ProductSetupService.GetStoreCatalogsAsync, which scans
// the links into the store's catalog) and passes them to every place that needs them. The setup service here records each
// store whose catalogs it works out.
[Trait("Category", "Unit")]
public class StoreCatalogsPerCallTests
{
    // The SKU put_products_on_sale's dry run sends.
    private static readonly string[] _skuOffSale = ["X-200"];

    // A new product's SEO record is a slug, which needs the code pages the platform registers at startup.
    static StoreCatalogsPerCallTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static ClaimsPrincipal ProductManager()
    {
        return McpTestUser.Create("product-manager").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update",
            "catalog:products:create"]);
    }

    // The view of the store, the check and the product's state take the same catalogs.
    [Fact]
    public async Task GetProduct_WorksOutTheStoresCatalogsOnce()
    {
        // Arrange
        var reads = new List<string>();
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => AddCountingSetup(x, reads));

        // Act
        var result = await CallAsync(harness, GlobalManager(), "get_product", new { store_id = StoreV, sku = "X-100" });

        // Assert
        result.EnsureSucceeded();
        Assert.Equal([StoreV], reads);
    }

    // The view of the store, the plan and the stores of the preview: the other stores' catalogs once each, for the preview.
    [Fact]
    public async Task SaveProducts_DryRun_WorksOutEachStoresCatalogsOnce()
    {
        // Arrange
        var reads = new List<string>();
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => AddCountingSetup(x, reads));
        object[] rows = [new { sku = "X-100", name = "Laser printer II" }];

        // Act
        var result = await CallAsync(harness, ProductManager(), "save_products", new { store_id = StoreX, expected_count = 1, products = rows, dryRun = true });

        // Assert
        result.EnsureSucceeded();
        Assert.Equal([StoreV, StoreX, StoreY], reads.Order(StringComparer.Ordinal));
    }

    // put_products_on_sale's dry run: the view of the store, the check and the stores of the preview.
    [Fact]
    public async Task PutProductsOnSale_DryRun_WorksOutEachStoresCatalogsOnce()
    {
        // Arrange
        var reads = new List<string>();
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => AddCountingSetup(x, reads));

        // Act
        var result = await CallAsync(harness, ProductManager(), "put_products_on_sale", new { store_id = StoreX, skus = _skuOffSale, expected_count = 1, dryRun = true });

        // Assert
        result.EnsureSucceeded();
        Assert.Equal([StoreV, StoreX, StoreY], reads.Order(StringComparer.Ordinal));
    }

    // The approved run of a change another user requested: the requester's view and plan take the approver's catalogs.
    [Theory]
    [InlineData("save_products")]
    [InlineData("put_products_on_sale")]
    public async Task ApprovedRun_ForAnotherRequester_WorksOutTheStoresCatalogsOnce(string tool)
    {
        // Arrange
        var data = new CatalogToolsTestData { Requester = ProductManager() };
        var reads = new List<string>();
        await using var harness = CreateHarness(data, x => AddCountingSetup(x, reads));
        object arguments = tool == "save_products"
            ? new { store_id = StoreX, expected_count = 1, products = new object[] { new { sku = "X-100", name = "Laser printer II" } } }
            : new { store_id = StoreX, expected_count = 1, skus = new[] { "X-200" } };

        // Act
        var result = await CallApprovedChangeAsync(harness, ProductManager(), tool, arguments, RequesterId);

        // Assert
        result.EnsureSucceeded();
        Assert.Equal([StoreX], reads);
    }

    // The job works them out for its run: the requester's view and the plan and apply of each batch, two here, take them.
    [Fact]
    public async Task SaveJob_WorksOutTheStoresCatalogsOncePerRun()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager(), Requester = ProductManager() };
        var reads = new List<string>();
        var rows = Enumerable.Range(1, ProductSaveJob.BatchSize + 1)
            .Select(x => JsonSerializer.SerializeToElement(new { sku = $"N-{x}", name = $"Product {x}", category = "Printers" }))
            .ToList();
        var payload = new ProductSaveJobPayload { StoreId = StoreX, UserId = JobUserId, RequesterId = RequesterId, Products = rows };

        // Act
        await CreateJob<ProductSaveJob>(data, x => AddCountingSetup(x, reads)).Execute(payload, new TestJobContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ProductSaveJob.BatchSize + 1, data.Products.Count(x => x.Code.StartsWith("N-", StringComparison.Ordinal)));
        Assert.Equal([StoreX], reads);
    }

    // The job of put_products_on_sale: the requester's view and the check of the batch take the run's catalogs.
    [Fact]
    public async Task ActionJob_WorksOutTheStoresCatalogsOncePerRun()
    {
        // Arrange
        var data = new CatalogToolsTestData { JobUser = ProductManager(), Requester = ProductManager() };
        var reads = new List<string>();
        var payload = new ProductActionJobPayload
        {
            StoreId = StoreX, UserId = JobUserId, RequesterId = RequesterId, Action = ProductActions.PutOnSale, Skus = ["X-100", "X-200"],
        };

        // Act
        await CreateJob<ProductActionJob>(data, x => AddCountingSetup(x, reads)).Execute(payload, new TestJobContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(data.GetProduct(OldPrinter).IsActive);
        Assert.Equal([StoreX], reads);
    }

    // The stores' catalogs the stores' sellers are found with are the ones each store's row takes.
    [Fact]
    public async Task GetCatalogOverview_WorksOutEachStoresCatalogsOnce()
    {
        // Arrange
        var reads = new List<string>();
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => AddCountingSetup(x, reads));

        // Act
        var result = await CallAsync(harness, GlobalManager(), "get_catalog_overview", new { });

        // Assert
        result.EnsureSucceeded();
        Assert.Equal([StoreV, StoreX, StoreY], reads.Order(StringComparer.Ordinal));
    }

    private static void AddCountingSetup(IServiceCollection services, List<string> reads)
    {
        services.AddTransient<IProductSetupService>(provider => ActivatorUtilities.CreateInstance<CountingProductSetupService>(provider, reads));
    }

    // The product setup, recording each store whose catalogs it works out.
    private sealed class CountingProductSetupService(List<string> reads, IEnumerable<IProductSetupPart> parts, IItemService itemService,
        ICatalogService catalogService, Func<ICatalogRepository> repositoryFactory, ISearchProvider searchProvider, IProductSetupFindings setupFindings,
        ILogger<ProductSetupService> logger)
        : ProductSetupService(parts, itemService, catalogService, repositoryFactory, searchProvider, setupFindings, logger)
    {
        public override Task<StoreCatalogs> GetStoreCatalogsAsync(Store store)
        {
            reads.Add(store.Id);

            return base.GetStoreCatalogsAsync(store);
        }
    }
}
