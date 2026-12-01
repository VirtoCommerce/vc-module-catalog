using System;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP.ProductSetup;

// The products the storefront lists, counted in the search index as the storefront lists them: products of the catalog or
// linked into it, visible, within their dates. Variations, hidden products and products outside their dates do not count.
[Trait("Category", "Unit")]
public class StorefrontProductIndexTests
{
    [Fact]
    public async Task CountListedAsync_CountsOnlyTheProductsTheStorefrontLists()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        var now = DateTime.UtcNow;
        data.Products.Add(Product("x-v1", "X-100-A", LaserX, now, mainProductId: LaserPrinter));
        data.Products.Add(Product("x-p4", "X-400", PrintersX, now, startDate: now.AddDays(5)));
        data.Products.Add(Product("x-p5", "X-500", PrintersX, now, endDate: now.AddDays(-1)));
        var index = new InMemoryProductIndex(data);
        var storefront = new StorefrontProductIndex(index);

        // Act
        var catalogX = await storefront.CountListedAsync(CatalogX, now);
        var virtualV = await storefront.CountListedAsync(CatalogV, now);
        // The index keeps outlines in lower case; Y's id has capitals.
        var catalogY = await storefront.CountListedAsync(CatalogY, now);
        data.GetProduct(LaserPrinter).IsActive = false;
        var catalogXHidden = await storefront.CountListedAsync(CatalogX, now);

        // Assert
        // X-100 only: X-200 is inactive, X-100-A a variation, X-400 not started, X-500 ended.
        Assert.Equal(1, catalogX);
        // V links X's Printers (X-100) and Y's Tools (the drill).
        Assert.Equal(2, virtualV);
        Assert.Equal(1, catalogY);
        Assert.Equal(0, catalogXHidden);
        Assert.All(index.Requests, x => Assert.Equal(1, x.Take));
    }

    private static CatalogProduct Product(string id, string sku, string categoryId, DateTime now, DateTime? startDate = null, DateTime? endDate = null,
        string mainProductId = null)
    {
        return new CatalogProduct
        {
            Id = id,
            Code = sku,
            Name = $"Product {sku}",
            CatalogId = CatalogX,
            CategoryId = categoryId,
            MainProductId = mainProductId,
            IsActive = true,
            IsBuyable = true,
            StartDate = startDate ?? now.AddDays(-30),
            EndDate = endDate,
            ModifiedDate = Saved,
            Images = [],
            Reviews = [],
            Properties = [],
        };
    }
}
