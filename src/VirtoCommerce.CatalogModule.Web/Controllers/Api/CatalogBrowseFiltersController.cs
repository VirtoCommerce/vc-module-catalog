using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using VirtoCommerce.CatalogModule.Core;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Search.BrowseFilters;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;

namespace VirtoCommerce.CatalogModule.Web.Controllers.Api
{
    [Route("api/catalog/aggregationproperties")]
    [ApiExplorerSettings(IgnoreApi = true)]
    [Authorize]
    public class CatalogBrowseFiltersController(
        IStoreService storeService,
        IPropertyService propertyService,
        IBrowseFilterService browseFilterService,
        IPropertyDictionaryItemSearchService propDictItemsSearchService,
        ISettingsManager settingsManager
        ) : Controller
    {
        /// <summary>
        /// Get aggregation properties for store
        /// </summary>
        /// <remarks>
        /// Returns all store aggregation properties: selected properties are ordered manually, unselected properties are ordered by name.
        /// </remarks>
        /// <param name="storeId">Store ID</param>
        [HttpGet]
        [Route("{storeId}/properties")]
        [Authorize(ModuleConstants.Security.Permissions.CatalogBrowseFiltersRead)]
        [ProducesResponseType(typeof(void), StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(void), StatusCodes.Status200OK)]
        public async Task<ActionResult<AggregationProperty[]>> GetAggregationProperties(string storeId)
        {
            var store = await storeService.GetNoCloneAsync(storeId, StoreResponseGroup.StoreInfo.ToString());
            if (store == null)
            {
                return NoContent();
            }

            var allProperties = await GetAllPropertiesAsync(store.Catalog, store.Currencies);
            var selectedProperties = await GetSelectedPropertiesAsync(storeId);

            // Remove duplicates and keep selected properties order
            var result = selectedProperties.Concat(allProperties)
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToArray();

            return Ok(result);
        }

        /// <summary>
        /// Set aggregation properties for store
        /// </summary>
        /// <param name="storeId">Store ID</param>
        /// <param name="browseFilterProperties"></param>
        [HttpPut]
        [Route("{storeId}/properties")]
        [Authorize(ModuleConstants.Security.Permissions.CatalogBrowseFiltersUpdate)]
        [ProducesResponseType(typeof(void), StatusCodes.Status204NoContent)]
        public async Task<ActionResult> SetAggregationProperties(string storeId, [FromBody] AggregationProperty[] browseFilterProperties)
        {
            var store = await storeService.GetNoCloneAsync(storeId, StoreResponseGroup.StoreInfo.ToString());
            if (store == null)
            {
                return NoContent();
            }

            var catalogProperties = await propertyService.GetAllCatalogPropertiesAsync(store.Catalog);
            var defaultAggregationSize = await settingsManager.GetValueAsync<int>(ModuleConstants.Settings.Search.DefaultAggregationSize);
            var filters = AbstractTypeFactory<BrowseFilterConverter>.TryCreateInstance()
                .ToFilters(browseFilterProperties, catalogProperties, store.Languages, defaultAggregationSize);

            await browseFilterService.SaveStoreAggregationsAsync(storeId, filters);

            return NoContent();
        }

        [HttpGet]
        [Route("{storeId}/properties/{propertyName}/values")]
        public async Task<ActionResult<string[]>> GetPropertyValues(string storeId, string propertyName)
        {
            var result = Array.Empty<string>();
            var store = await storeService.GetNoCloneAsync(storeId, StoreResponseGroup.StoreInfo.ToString());
            if (store != null)
            {
                var catalogProperties = await propertyService.GetAllCatalogPropertiesAsync(store.Catalog);
                var property = catalogProperties.FirstOrDefault(p => p.Name.EqualsIgnoreCase(propertyName) && p.Dictionary);
                if (property != null)
                {
                    var searchResult = await propDictItemsSearchService.SearchAsync(new PropertyDictionaryItemSearchCriteria { PropertyIds = new[] { property.Id }, Take = int.MaxValue }, clone: true);
                    result = searchResult.Results.Select(x => x.Alias).Distinct().ToArray();
                }
            }
            return Ok(result);
        }


        private async Task<IList<AggregationProperty>> GetAllPropertiesAsync(string catalogId, IEnumerable<string> currencies)
        {
            var converter = AbstractTypeFactory<BrowseFilterConverter>.TryCreateInstance();
            var result = (await propertyService.GetAllCatalogPropertiesAsync(catalogId))
                            .Select(p => new AggregationProperty { Type = BrowseFilterConverter.AttributeType, Name = p.Name, MeasureId = p.MeasureId })
                            .ToList();

            result.AddRange(currencies.Select(c => new AggregationProperty { Type = BrowseFilterConverter.PriceRangeType, Name = converter.GetPriceRowName(c), Currency = c }));
            result.AddRange(converter.GetIndexKeys().Select(x => new AggregationProperty { Type = BrowseFilterConverter.AttributeType, Name = x, Size = 0 }));

            return result;
        }

        private async Task<IList<AggregationProperty>> GetSelectedPropertiesAsync(string storeId)
        {
            var allFilters = await browseFilterService.GetStoreAggregationsAsync(storeId);
            var converter = AbstractTypeFactory<BrowseFilterConverter>.TryCreateInstance();

            return allFilters?.Select(converter.ToRow).Where(x => x != null).ToList() ?? [];
        }
    }
}
