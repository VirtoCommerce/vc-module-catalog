using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Data.Services;
using Xunit;

namespace VirtoCommerce.CatalogModule.Tests;

public class PropertyServiceLoadDependenciesTests
{
    [Fact]
    public async Task LoadDependenciesAsync_ReadsOnlyCatalogsOfProperties()
    {
        List<CatalogSearchCriteria> requests = [];
        var catalogs = Enumerable.Range(0, 250).Select(x => new Catalog { Id = $"catalog-{x}" }).ToList();
        var service = new TestPropertyService(CreateCatalogSearchService(catalogs, requests));
        var properties = new[]
        {
            new Property { Id = "p1", CatalogId = "catalog-1" },
            new Property { Id = "p2", CatalogId = "CATALOG-1" },
            new Property { Id = "p3", CatalogId = "catalog-200" },
            new Property { Id = "p4" },
        };

        await service.LoadDependencies(properties);

        Assert.Equal("catalog-1", properties[0].Catalog.Id);
        Assert.Equal("catalog-1", properties[1].Catalog.Id);
        Assert.Equal("catalog-200", properties[2].Catalog.Id);
        Assert.Null(properties[3].Catalog);
        var request = Assert.Single(requests);
        Assert.Equal(["catalog-1", "catalog-200"], request.CatalogIds);
        Assert.NotEqual(int.MaxValue, request.Take);
    }

    [Fact]
    public async Task LoadDependenciesAsync_WithoutCatalogIds_DoesNotSearch()
    {
        List<CatalogSearchCriteria> requests = [];
        var service = new TestPropertyService(CreateCatalogSearchService([], requests));

        await service.LoadDependencies([new Property { Id = "p1" }]);

        Assert.Empty(requests);
    }

    private static ICatalogSearchService CreateCatalogSearchService(List<Catalog> catalogs, List<CatalogSearchCriteria> requests)
    {
        var searchService = new Mock<ICatalogSearchService>();
        searchService
            .Setup(x => x.SearchAsync(It.IsAny<CatalogSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((CatalogSearchCriteria criteria, bool _) =>
            {
                requests.Add(new CatalogSearchCriteria { CatalogIds = criteria.CatalogIds, Skip = criteria.Skip, Take = criteria.Take });

                var found = catalogs.Where(x => criteria.CatalogIds.Contains(x.Id)).ToList();
                return new CatalogSearchResult { TotalCount = found.Count, Results = [.. found.Skip(criteria.Skip).Take(criteria.Take)] };
            });

        return searchService.Object;
    }

    private sealed class TestPropertyService(ICatalogSearchService catalogSearchService)
        : PropertyService(null, null, null, catalogSearchService, null, null)
    {
        public Task LoadDependencies(Property[] properties)
        {
            return LoadDependenciesAsync(properties);
        }
    }
}
