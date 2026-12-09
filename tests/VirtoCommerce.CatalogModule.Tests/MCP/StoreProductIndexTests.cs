using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestData;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// A store's products in the search index, as the read tools count and list them: products, not their variations, which
// customers reach through their product.
[Trait("Category", "Unit")]
public class StoreProductIndexTests
{
    [Fact]
    public async Task CountAndSearch_TakeProducts_NotVariations()
    {
        // Arrange
        var data = new CatalogToolsTestData();
        data.Products.Add(new CatalogProduct
        {
            Id = "x-v1",
            Code = "X-100-A",
            Name = "Laser printer, A4",
            CatalogId = CatalogX,
            CategoryId = LaserX,
            MainProductId = LaserPrinter,
            IsActive = true,
            IsBuyable = true,
            StartDate = Saved.AddDays(-30),
            ModifiedDate = Saved,
            Images = [],
            Reviews = [],
            Properties = [],
        });
        var index = new InMemoryProductIndex(data);
        var storeIndex = new StoreProductIndex(index, new StorefrontProductIndex(index));
        var catalog = data.GetCatalog(CatalogX);
        var view = new CatalogStoreView { Store = data.Stores.First(x => x.Id == StoreX), StoreCatalog = catalog, ReadableCatalogs = [catalog] };

        // Act
        var count = await storeIndex.CountAsync(view);
        var (ids, total) = await storeIndex.SearchAsync(view, keyword: null, outline: null, sorting: null, skip: 0, take: 10);

        // Assert
        Assert.Equal(2, count);
        Assert.Equal(2, total);
        Assert.Equal([LaserPrinter, OldPrinter], ids.Order());
    }
}
