using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Data.Authorization;
using VirtoCommerce.CatalogModule.MCP.Jobs;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.MCP.Testing;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// What a call, or a job run, looks up once and reuses: each category path its rows name, for each user's view of the
// store, across the batches of a job; and each catalog's permission, for the products or categories of one list, as the
// catalog handler decides them by their catalog id alone.
[Trait("Category", "Unit")]
public class LookupsPerRunTests
{
    // A new product's SEO record is a slug, which needs the code pages the platform registers at startup.
    static LookupsPerRunTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static ClaimsPrincipal ProductManager()
    {
        return McpTestUser.Create("product-manager").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, "catalog:update",
            "catalog:products:create"]);
    }

    // The product permissions limited to catalog X, which the catalog handler decides for each object.
    private static ClaimsPrincipal ProductManagerOfX()
    {
        var user = McpTestUser.Create("product-manager-of-x").WithPermissions("catalog:access", "store:read");
        foreach (var permission in CatalogReadPermissions.Concat(["catalog:update", "catalog:products:create"]))
        {
            user.WithScopedPermission(permission, CatalogScope, CatalogX);
        }

        return user;
    }

    // Two batches name the same category: the job walks its path once, as the second batch takes the first one's.
    [Fact]
    public async Task SaveJob_ResolvesEachCategoryPathOncePerRun()
    {
        // Arrange
        var oneBatch = new CatalogToolsTestData { JobUser = ProductManager() };
        var twoBatches = new CatalogToolsTestData { JobUser = ProductManager() };

        // Act
        await RunSaveJobAsync(oneBatch, 1);
        await RunSaveJobAsync(twoBatches, ProductSaveJob.BatchSize + 1);

        // Assert
        Assert.Equal(ProductSaveJob.BatchSize + 1, twoBatches.Products.Count(x => x.Code.StartsWith("N-", StringComparison.Ordinal)));
        Assert.NotEmpty(oneBatch.Searches);
        Assert.Equal(oneBatch.Searches, twoBatches.Searches);
    }

    // The rows of one catalog need one check of each product permission, for a user whose permissions are limited to it:
    // catalog:products:update for the existing products, catalog:products:create for the new ones.
    [Fact]
    public async Task SaveProducts_ChecksEachProductPermissionOncePerCatalog()
    {
        // Arrange
        var checks = new List<string>();
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => x.AddSingleton<IAuthorizationHandler>(new RecordingHandler(checks)));
        object[] rows =
        [
            new { sku = "X-100", name = "Laser printer II" },
            new { sku = "X-200", name = "Old printer II" },
            new { sku = "NEW-1", name = "Inkjet 5", category = "Printers" },
            new { sku = "NEW-2", name = "Inkjet 6", category = "Printers" },
        ];

        // Act
        var result = await CallAsync(harness, ProductManagerOfX(), "save_products", new { store_id = StoreX, expected_count = rows.Length, products = rows, dryRun = true });

        // Assert
        result.EnsureSucceeded();
        Assert.Equal([$"catalog:products:create {nameof(CatalogProduct)} {CatalogX}", $"catalog:products:update {nameof(CatalogProduct)} {CatalogX}"],
            checks.Where(x => x.StartsWith("catalog:products:create", StringComparison.Ordinal) || x.StartsWith("catalog:products:update", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    // The products of one catalog that an action names need one check of its permission.
    [Fact]
    public async Task PutProductsOnSale_ChecksTheProductPermissionOncePerCatalog()
    {
        // Arrange
        var checks = new List<string>();
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => x.AddSingleton<IAuthorizationHandler>(new RecordingHandler(checks)));
        string[] skus = ["X-100", "X-200"];

        // Act
        var result = await CallAsync(harness, ProductManagerOfX(), "put_products_on_sale", new { store_id = StoreX, skus, expected_count = skus.Length, dryRun = true });

        // Assert
        result.EnsureSucceeded();
        Assert.Equal([$"catalog:products:update {nameof(CatalogProduct)} {CatalogX}"],
            checks.Where(x => x.StartsWith("catalog:products:update", StringComparison.Ordinal)));
    }

    // The categories of one level, all of catalog X, need one check of catalog:categories:read.
    [Fact]
    public async Task GetCatalogStructure_ChecksTheCategoriesOfALevelOncePerCatalog()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Categories.Add(new Category { Id = "x-scanners", Code = "scanners", Name = "Scanners", CatalogId = CatalogX, IsActive = true });
        data.Categories.Add(new Category { Id = "x-paper", Code = "paper", Name = "Paper", CatalogId = CatalogX, IsActive = true });
        var checks = new List<string>();
        await using var harness = CreateHarness(data, x => x.AddSingleton<IAuthorizationHandler>(new RecordingHandler(checks)));

        // Act
        var result = await CallAsync(harness, ManagerOf(CatalogX), "get_catalog_structure", new { catalog_id = CatalogX, depth = 1 });

        // Assert
        result.EnsureSucceeded();
        Assert.Equal([$"catalog:categories:read {nameof(Category)} {CatalogX}"],
            checks.Where(x => x.StartsWith($"catalog:categories:read {nameof(Category)}", StringComparison.Ordinal)));
    }

    private static async Task RunSaveJobAsync(CatalogToolsTestData data, int count)
    {
        var rows = Enumerable.Range(1, count)
            .Select(x => JsonSerializer.SerializeToElement(new { sku = $"N-{x}", name = $"Product {x}", category = "Printers > Laser" }))
            .ToList();
        var payload = new ProductSaveJobPayload { StoreId = StoreX, UserId = JobUserId, Products = rows };

        await CreateJob<ProductSaveJob>(data).Execute(payload, new TestJobContext(), TestContext.Current.CancellationToken);
    }

    // Records each check of a catalog permission: "permission resource-type catalog-id".
    private sealed class RecordingHandler(List<string> checks) : IAuthorizationHandler
    {
        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            foreach (var requirement in context.Requirements.OfType<CatalogAuthorizationRequirement>())
            {
                var catalogId = context.Resource is IHasCatalogId resource ? resource.CatalogId : null;
                checks.Add($"{requirement.Permission} {context.Resource?.GetType().Name} {catalogId}");
            }

            return Task.CompletedTask;
        }
    }
}
