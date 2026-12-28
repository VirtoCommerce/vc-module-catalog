using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Configuration;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Data.Model;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Data.Infrastructure;

namespace VirtoCommerce.CatalogModule.Data.Repositories
{
    public class CatalogRepositoryImpl : DbContextRepositoryBase<CatalogDbContext>, ICatalogRepository
    {
        private readonly ICatalogRawDatabaseCommand _rawDatabaseCommand;
        private const int _pageSize = 500;
        private const int _commandTimeoutInSeconds = 900; // 15 minutes for heavy operations

        public CatalogRepositoryImpl(CatalogDbContext dbContext, ICatalogRawDatabaseCommand rawDatabaseCommand)
            : base(dbContext)
        {
            _rawDatabaseCommand = rawDatabaseCommand;

            // Resolves Breaking changes in EF Core 7.0 (EF7) when EF Core will not automatically delete orphans because all FKs are nullable.
            // https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-7.0/breaking-changes?tabs=v7#orphaned-dependents-of-optional-relationships-are-not-automatically-deleted
            dbContext.SavingChanges += OnSavingChanges;
        }

        public IQueryable<CategoryEntity> Categories => DbContext.Set<CategoryEntity>();
        public IQueryable<CatalogEntity> Catalogs => DbContext.Set<CatalogEntity>();
        public IQueryable<PropertyValueEntity> PropertyValues => DbContext.Set<PropertyValueEntity>();
        public IQueryable<ImageEntity> Images => DbContext.Set<ImageEntity>();
        public IQueryable<AssetEntity> Assets => DbContext.Set<AssetEntity>();
        public IQueryable<VideoEntity> Videos => DbContext.Set<VideoEntity>();
        public IQueryable<ItemEntity> Items => DbContext.Set<ItemEntity>();
        public IQueryable<EditorialReviewEntity> EditorialReviews => DbContext.Set<EditorialReviewEntity>();
        public IQueryable<CategoryDescriptionEntity> CategoryDescriptions => DbContext.Set<CategoryDescriptionEntity>();
        public IQueryable<PropertyEntity> Properties => DbContext.Set<PropertyEntity>();
        public IQueryable<PropertyGroupEntity> PropertyGroups => DbContext.Set<PropertyGroupEntity>();
        public IQueryable<PropertyDictionaryItemEntity> PropertyDictionaryItems => DbContext.Set<PropertyDictionaryItemEntity>();
        public IQueryable<PropertyDictionaryValueEntity> PropertyDictionaryValues => DbContext.Set<PropertyDictionaryValueEntity>();
        public IQueryable<PropertyDisplayNameEntity> PropertyDisplayNames => DbContext.Set<PropertyDisplayNameEntity>();
        public IQueryable<PropertyAttributeEntity> PropertyAttributes => DbContext.Set<PropertyAttributeEntity>();
        public IQueryable<CategoryItemRelationEntity> CategoryItemRelations => DbContext.Set<CategoryItemRelationEntity>();
        public IQueryable<AssociationEntity> Associations => DbContext.Set<AssociationEntity>();
        public IQueryable<CategoryRelationEntity> CategoryLinks => DbContext.Set<CategoryRelationEntity>();
        public IQueryable<PropertyValidationRuleEntity> PropertyValidationRules => DbContext.Set<PropertyValidationRuleEntity>();
        public IQueryable<SeoInfoEntity> SeoInfos => DbContext.Set<SeoInfoEntity>();
        public IQueryable<MeasureEntity> Measures => DbContext.Set<MeasureEntity>();
        public IQueryable<MeasureUnitEntity> MeasureUnits => DbContext.Set<MeasureUnitEntity>();
        public IQueryable<ProductConfigurationEntity> ProductConfigurations => DbContext.Set<ProductConfigurationEntity>();
        public IQueryable<ProductConfigurationSectionEntity> ProductConfigurationSections => DbContext.Set<ProductConfigurationSectionEntity>();
        public IQueryable<ProductConfigurationOptionEntity> ProductConfigurationOptions => DbContext.Set<ProductConfigurationOptionEntity>();
        public IQueryable<AutomaticLinkQueryEntity> AutomaticLinkQueries => DbContext.Set<AutomaticLinkQueryEntity>();

        public virtual async Task<IList<ProductConfigurationEntity>> GetConfigurationsByIdsAsync(IList<string> ids, string responseGroup = null, CancellationToken cancellationToken = default)
        {
            var rg = EnumUtility.SafeParseFlags(responseGroup, ProductConfigurationResponseGroup.Full);

            // Use Include/ThenInclude for nested collections rather than three separate ToListAsync
            // calls + relationship fixup. Fixup against the `NullCollection<T>` initializer on
            // `section.Options` was not reliably populating the navigation, which broke the Patch
            // upsert path (it saw an empty target.Options and treated every manifest option as
            // Added — surfacing as 0-row DbUpdateConcurrencyException on commit).
            // WithOptions implies WithSections — Sections must be loaded before ThenInclude can reach Options.
            // We normalize once so callers don't need to know about the implication.
            var includeSections = rg.HasFlag(ProductConfigurationResponseGroup.Sections) || rg.HasFlag(ProductConfigurationResponseGroup.Options);
            var includeOptions = rg.HasFlag(ProductConfigurationResponseGroup.Options);

            IQueryable<ProductConfigurationEntity> query = ProductConfigurations.Where(x => ids.Contains(x.Id));
            if (includeSections)
            {
                query = includeOptions
                    ? query.Include(x => x.Sections).ThenInclude(x => x.Options)
                    : query.Include(x => x.Sections);
                // AsSplitQuery only matters when a collection navigation is included.
                query = query.AsSplitQuery();
            }

            var configurations = await query.ToListAsync(cancellationToken);

            if (rg.HasFlag(ProductConfigurationResponseGroup.Products) && configurations.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var productIds = configurations
                    .SelectMany(c => c.Sections)
                    .SelectMany(s => s.Options)
                    .Where(o => !string.IsNullOrEmpty(o.ProductId))
                    .Select(o => o.ProductId)
                    .Distinct()
                    .ToList();
                if (productIds.Count > 0)
                {
                    await GetItemByIdsAsync(productIds, nameof(ItemResponseGroup.ItemInfo));
                }
            }

            return configurations;
        }

        public virtual async Task<IList<CatalogEntity>> GetCatalogsByIdsAsync(IList<string> catalogIds)
        {
            if (catalogIds.IsNullOrEmpty())
            {
                return Array.Empty<CatalogEntity>();
            }

            var result = await Catalogs
                .Include(x => x.CatalogLanguages)
                .Include(x => x.IncomingLinks)
                .Include(x => x.SeoInfos)
                .Where(x => catalogIds.Contains(x.Id))
                .AsSplitQuery()
                .ToListAsync();

            if (result.Any())
            {
                //https://docs.microsoft.com/en-us/ef/core/querying/async

                if (catalogIds.Count == 1)
                {
                    var catalogId = catalogIds.First();
                    await PropertyValues
                        .Include(x => x.DictionaryItem.DictionaryItemValues)
                        .Where(x => x.CatalogId == catalogId && x.CategoryId == null)
                        .AsSplitQuery()
                        .LoadAsync();
                }
                else
                {
                    await PropertyValues
                        .Include(x => x.DictionaryItem.DictionaryItemValues)
                        .Where(x => catalogIds.Contains(x.CatalogId) && x.CategoryId == null)
                        .AsSplitQuery()
                        .LoadAsync();
                }

                await SeoInfos.Where(x => catalogIds.Contains(x.CatalogId)).LoadAsync();

                await PropertyGroups
                    .Where(x => catalogIds.Contains(x.CatalogId))
                    .Include(x => x.LocalizedNames)
                    .Include(x => x.LocalizedDescriptions)
                    .AsSplitQuery()
                    .LoadAsync();

                var catalogPropertiesIds = await Properties
                    .Where(x => catalogIds.Contains(x.CatalogId) && x.CategoryId == null)
                    .Select(x => x.Id)
                    .ToListAsync();

                await GetPropertiesByIdsAsync(catalogPropertiesIds);
            }

            return result;
        }

        public virtual async Task<IList<CategoryEntity>> GetCategoriesByIdsAsync(IList<string> categoriesIds, string responseGroup)
        {
            if (categoriesIds.IsNullOrEmpty())
            {
                return Array.Empty<CategoryEntity>();
            }

            var result = await Categories
                .Include(x => x.LocalizedNames)
                .Where(x => categoriesIds.Contains(x.Id))
                .AsSplitQuery()
                .ToListAsync();

            if (result.Any())
            {
                var categoryResponseGroup = EnumUtility.SafeParseFlags(responseGroup, CategoryResponseGroup.Full);

                if (categoryResponseGroup.HasFlag(CategoryResponseGroup.WithOutlines))
                {
                    categoryResponseGroup |= CategoryResponseGroup.WithLinks | CategoryResponseGroup.WithParents;
                }

                if (categoryResponseGroup.HasFlag(CategoryResponseGroup.WithLinks))
                {
                    await CategoryLinks.Where(x => categoriesIds.Contains(x.TargetCategoryId)).LoadAsync();
                    await CategoryLinks.Where(x => categoriesIds.Contains(x.SourceCategoryId)).LoadAsync();
                }

                if (categoryResponseGroup.HasFlag(CategoryResponseGroup.WithImages))
                {
                    await Images.Where(x => categoriesIds.Contains(x.CategoryId)).LoadAsync();
                }

                if (categoryResponseGroup.HasFlag(CategoryResponseGroup.WithAssets))
                {
                    await Assets.Where(x => categoriesIds.Contains(x.CategoryId)).LoadAsync();
                }

                if (categoryResponseGroup.HasFlag(CategoryResponseGroup.WithSeo))
                {
                    await SeoInfos.Where(x => categoriesIds.Contains(x.CategoryId)).LoadAsync();
                }

                if (categoryResponseGroup.HasFlag(CategoryResponseGroup.WithDescriptions))
                {
                    await CategoryDescriptions.Where(x => categoriesIds.Contains(x.CategoryId)).LoadAsync();
                }

                //Load all properties meta information and information for inheritance
                if (categoryResponseGroup.HasFlag(CategoryResponseGroup.WithProperties))
                {
                    if (categoriesIds.Count == 1)
                    {
                        // Improve CPU
                        var categoryId = categoriesIds.First();
                        await PropertyValues
                            .Include(x => x.DictionaryItem.DictionaryItemValues)
                            .Where(x => x.CategoryId == categoryId)
                            .AsSplitQuery()
                            .LoadAsync();
                    }
                    else
                    {
                        //Load category property values by separate query
                        await PropertyValues
                            .Include(x => x.DictionaryItem.DictionaryItemValues)
                            .Where(x => categoriesIds.Contains(x.CategoryId))
                            .AsSplitQuery()
                            .LoadAsync();
                    }

                    var categoryPropertiesIds = await Properties
                        .Where(x => categoriesIds.Contains(x.CategoryId))
                        .Select(x => x.Id)
                        .ToListAsync();

                    await GetPropertiesByIdsAsync(categoryPropertiesIds);
                }
            }

            return result;
        }

        public virtual async Task<IList<ItemEntity>> GetItemByIdsAsync(IList<string> itemIds, string responseGroup = null)
        {
            if (itemIds.IsNullOrEmpty())
            {
                return Array.Empty<ItemEntity>();
            }

            var result = await Items
                .Include(x => x.LocalizedNames)
                .Where(x => itemIds.Contains(x.Id))
                .AsSplitQuery()
                .ToListAsync();

            if (result.Any())
            {
                var itemResponseGroup = EnumUtility.SafeParseFlags(responseGroup, ItemResponseGroup.ItemLarge);

                if (itemResponseGroup.HasFlag(ItemResponseGroup.Outlines))
                {
                    itemResponseGroup |= ItemResponseGroup.Links;
                }

                if (itemResponseGroup.HasFlag(ItemResponseGroup.ItemProperties))
                {
                    if (itemIds.Count == 1)
                    {
                        var itemId = itemIds.First();
                        await PropertyValues
                            .Include(x => x.DictionaryItem.DictionaryItemValues)
                            .Where(x => x.ItemId == itemId)
                            .AsSplitQuery()
                            .LoadAsync();
                    }
                    else
                    {
                        await PropertyValues
                            .Include(x => x.DictionaryItem.DictionaryItemValues)
                            .Where(x => itemIds.Contains(x.ItemId))
                            .AsSplitQuery()
                            .LoadAsync();
                    }
                }

                if (itemResponseGroup.HasFlag(ItemResponseGroup.Links))
                {
                    await CategoryItemRelations.Where(x => itemIds.Contains(x.ItemId)).LoadAsync();
                }

                if (itemResponseGroup.HasFlag(ItemResponseGroup.WithImages))
                {
                    await Images.Where(x => itemIds.Contains(x.ItemId)).LoadAsync();
                }

                if (itemResponseGroup.HasFlag(ItemResponseGroup.ItemAssets))
                {
                    await Assets.Where(x => itemIds.Contains(x.ItemId)).LoadAsync();
                }

                if (itemResponseGroup.HasFlag(ItemResponseGroup.ItemEditorialReviews))
                {
                    await EditorialReviews.Where(x => itemIds.Contains(x.ItemId)).LoadAsync();
                }

                if (itemResponseGroup.HasFlag(ItemResponseGroup.WithSeo))
                {
                    await SeoInfos.Where(x => itemIds.Contains(x.ItemId)).LoadAsync();
                }

                // IDs of the loaded variations. Associations are stored per item, so a variation's own
                // associations can only be loaded by including its id in the association queries below.
                var variationIds = new List<string>();

#pragma warning disable CS0618 // Variations can be used here
                if (itemResponseGroup.HasFlag(ItemResponseGroup.Variations))
#pragma warning restore CS0618
                {
                    // Recursive variation load — measure performance for very large variation graphs before
                    // turning this on by default. Currently opted in via the deprecated `Variations` flag only.
                    IQueryable<ItemEntity> variationsQuery = Items
                        .Where(x => itemIds.Contains(x.ParentId))
                        .Include(x => x.Images)
                        .Include(x => x.ItemPropertyValues)
                        .ThenInclude(x => x.DictionaryItem.DictionaryItemValues);

                    if (itemResponseGroup.HasFlag(ItemResponseGroup.ItemAssets))
                    {
                        variationsQuery = variationsQuery.Include(x => x.Assets);
                    }

                    if (itemResponseGroup.HasFlag(ItemResponseGroup.ItemEditorialReviews))
                    {
                        variationsQuery = variationsQuery.Include(x => x.EditorialReviews);
                    }

                    if (itemResponseGroup.HasFlag(ItemResponseGroup.Seo))
                    {
                        variationsQuery = variationsQuery.Include(x => x.SeoInfos);
                    }

                    // Materialize (instead of LoadAsync) so we can also load the variations' own associations.
                    // The entities stay tracked, so EF relationship fixup still attaches them to their parents.
                    var variations = await variationsQuery.AsSplitQuery().ToListAsync();
                    variationIds = variations.Select(x => x.Id).ToList();
                }

                if (itemResponseGroup.HasFlag(ItemResponseGroup.ItemAssociations))
                {
                    // Include variation ids so that per-variation associations are loaded when variations were requested.
                    var associationItemIds = itemIds.Concat(variationIds).ToList();

                    var associations = await Associations
                        .Where(x => associationItemIds.Contains(x.ItemId))
                        .ToListAsync();

                    var associatedProductIds = associations
                        .Where(x => x.AssociatedItemId != null)
                        .Select(x => x.AssociatedItemId)
                        .Distinct()
                        .ToList();

                    var associatedCategoryIds = associations
                        .Where(x => x.AssociatedCategoryId != null)
                        .Select(x => x.AssociatedCategoryId)
                        .Distinct()
                        .ToList();

                    await GetItemByIdsAsync(associatedProductIds, (ItemResponseGroup.ItemInfo | ItemResponseGroup.ItemAssets).ToString());
                    await GetCategoriesByIdsAsync(associatedCategoryIds, (CategoryResponseGroup.Info | CategoryResponseGroup.WithImages).ToString());
                }

                if (itemResponseGroup.HasFlag(ItemResponseGroup.ReferencedAssociations))
                {
                    // Include variation ids so that associations referencing a variation are loaded too.
                    var referencedItemIds = itemIds.Concat(variationIds).ToList();

                    var referencedAssociations = await Associations
                        .Where(x => referencedItemIds.Contains(x.AssociatedItemId))
                        .ToListAsync();

                    var referencedProductIds = referencedAssociations
                        .Select(x => x.ItemId)
                        .Distinct()
                        .ToList();

                    await GetItemByIdsAsync(referencedProductIds, nameof(ItemResponseGroup.ItemInfo));
                }

                // Load parents
                var parentIds = result
                    .Where(x => x.Parent == null && x.ParentId != null)
                    .Select(x => x.ParentId)
                    .ToList();

                await GetItemByIdsAsync(parentIds, responseGroup);
            }

            return result;
        }

        public virtual async Task<IList<PropertyEntity>> GetPropertiesByIdsAsync(IList<string> propIds, bool loadDictValues = false)
        {
            if (propIds.IsNullOrEmpty())
            {
                return Array.Empty<PropertyEntity>();
            }

            var result = new List<PropertyEntity>();
            // Used breaking query EF performance concept https://msdn.microsoft.com/en-us/data/hh949853.aspx#8
            // Split query to avoid excessive memory usage for large number of properties
            foreach (var idsPage in propIds.Paginate(_pageSize))
            {
                var resultBatch = await Properties
                    .Where(x => idsPage.Contains(x.Id))
                    .Include(x => x.PropertyAttributes)
                    .Include(x => x.DisplayNames)
                    .Include(x => x.ValidationRules)
                    .AsSplitQuery()
                    .ToListAsync();

                result.AddRange(resultBatch);
            }

            if (result.Count != 0 && loadDictValues)
            {
                foreach (var idsPage in propIds.Paginate(_pageSize))
                {
                    await PropertyDictionaryItems
                        .Include(x => x.DictionaryItemValues)
                        .Where(x => idsPage.Contains(x.PropertyId))
                        .AsSplitQuery()
                        .LoadAsync();
                }
            }

            return result;
        }

        public virtual async Task<IList<PropertyGroupEntity>> GetPropertyGroupsByIdsAsync(IList<string> ids, string responseGroup)
        {
            if (ids.IsNullOrEmpty())
            {
                return [];
            }

            var propertyGroupsQuery = ids.Count == 1
                ? PropertyGroups.Where(x => x.Id == ids.First())
                : PropertyGroups.Where(x => ids.Contains(x.Id));

            var result = await propertyGroupsQuery
                .Include(x => x.LocalizedNames)
                .Include(x => x.LocalizedDescriptions)
                .AsSplitQuery()
                .ToListAsync();

            return result;
        }

        /// <summary>
        /// Returned all properties belongs to specified catalog
        /// For virtual catalog also include all properties for categories linked to this virtual catalog
        /// </summary>
        /// <param name="catalogId"></param>
        /// <returns></returns>
        public virtual async Task<IList<PropertyEntity>> GetAllCatalogPropertiesAsync(string catalogId)
        {
            if (string.IsNullOrEmpty(catalogId))
            {
                return Array.Empty<PropertyEntity>();
            }

            var catalog = await Catalogs.FirstOrDefaultAsync(x => x.Id == catalogId);
            if (catalog == null)
            {
                return Array.Empty<PropertyEntity>();
            }

            if (!catalog.Virtual)
            {
                var propertyIds = await Properties
                    .Where(x => x.CatalogId == catalogId)
                    .Select(x => x.Id)
                    .ToListAsync();

                return await GetPropertiesByIdsAsync(propertyIds);
            }

            // Get all category relations
            var linkedCategoryIds = await CategoryLinks
                .Where(x => x.TargetCatalogId == catalogId)
                .Select(x => x.SourceCategoryId)
                .Distinct()
                .ToListAsync();

            // linked product categories
            var linkedProductCategoryIds = await CategoryItemRelations
                .Where(x => x.CatalogId == catalogId)
                .Join(Items, link => link.ItemId, item => item.Id, (link, item) => item)
                .Select(x => x.CategoryId)
                .Distinct()
                .ToListAsync();

            // linked products catalogs for products without category
            var categorylessItemsCatalogIds = await CategoryItemRelations
                .Where(x => x.CatalogId == catalogId)
                .Join(Items, link => link.ItemId, item => item.Id, (link, item) => item)
                .Where(x => x.CategoryId == null)
                .Select(x => x.CatalogId)
                .Distinct()
                .ToListAsync();

            linkedCategoryIds = linkedCategoryIds.Concat(linkedProductCategoryIds)
                .Distinct()
                .Where(x => x != null)
                .ToList();

            var expandedFlatLinkedCategoryIds = linkedCategoryIds.Concat(await GetAllChildrenCategoriesIdsAsync(linkedCategoryIds))
                .Distinct()
                .ToList();

            var linkedCatalogIds = await Categories
                .Where(x => expandedFlatLinkedCategoryIds.Contains(x.Id))
                .Select(x => x.CatalogId)
                .Distinct()
                .ToListAsync();

            linkedCatalogIds = linkedCatalogIds.Concat(categorylessItemsCatalogIds)
                .Distinct()
                .ToList();

            var result = await Properties
                .Where(x => linkedCatalogIds.Contains(x.CatalogId))
                .Include(x => x.PropertyAttributes)
                .Include(x => x.DisplayNames)
                .Include(x => x.ValidationRules)
                .AsSplitQuery()
                .ToListAsync();

            return result;
        }

        public virtual async Task<IList<PropertyDictionaryItemEntity>> GetPropertyDictionaryItemsByIdsAsync(IList<string> dictItemIds)
        {
            if (dictItemIds.IsNullOrEmpty())
            {
                return Array.Empty<PropertyDictionaryItemEntity>();
            }

            return await PropertyDictionaryItems
                .Include(x => x.DictionaryItemValues)
                .Where(x => dictItemIds.Contains(x.Id))
                .AsSplitQuery()
                .ToListAsync();
        }

        public virtual async Task<IList<AssociationEntity>> GetAssociationsByIdsAsync(IList<string> associationIds)
        {
            if (associationIds.IsNullOrEmpty())
            {
                return Array.Empty<AssociationEntity>();
            }

            return await Associations
                .Where(x => associationIds.Contains(x.Id))
                .ToListAsync();
        }

        public virtual Task<IList<string>> GetAllSeoDuplicatesIdsAsync()
        {
            return _rawDatabaseCommand.GetAllSeoDuplicatesIdsAsync(DbContext);
        }

        public virtual Task<IList<CategoryHierarchyItem>> GetChildCategoriesAsync(IList<string> categoryIds)
        {
            return _rawDatabaseCommand.GetChildCategoriesAsync(DbContext, categoryIds);
        }

        public virtual async Task<IList<string>> GetAllChildrenCategoriesIdsAsync(IList<string> categoryIds)
        {
            return (await _rawDatabaseCommand.GetChildCategoriesAsync(DbContext, categoryIds)).Select(c => c.Id).ToList();
        }

        /// <summary>
        /// Public method to remove items with transaction management.
        /// Uses ExecutionStrategy for compatibility with retry logic.
        /// </summary>
        public virtual async Task RemoveItemsAsync(IList<string> itemIds)
        {
            if (itemIds.IsNullOrEmpty())
            {
                return;
            }

            await ExecuteInTransactionWithTimeoutAsync(() => RemoveItemsInternalAsync(itemIds));
        }

        /// <summary>
        /// Internal method to remove items without transaction management.
        /// Used for composition within other transactional methods.
        /// </summary>
        protected virtual async Task RemoveItemsInternalAsync(IList<string> itemIds)
        {
            await _rawDatabaseCommand.RemoveItemsAsync(DbContext, itemIds);
        }

        /// <summary>
        /// Public method to remove categories with transaction management.
        /// Uses ExecutionStrategy for compatibility with retry logic.
        /// </summary>
        public virtual async Task RemoveCategoriesAsync(IList<string> ids)
        {
            if (ids.IsNullOrEmpty())
            {
                return;
            }

            await ExecuteInTransactionWithTimeoutAsync(() => RemoveCategoriesInternalAsync(ids));
        }

        /// <summary>
        /// Internal method to remove categories without transaction management.
        /// Used for composition within other transactional methods.
        /// </summary>
        protected virtual async Task RemoveCategoriesInternalAsync(IList<string> ids)
        {
            var allCategoryIds = new List<CategoryHierarchyItem>();
            allCategoryIds.AddRange(ids.Select(id =>
                new CategoryHierarchyItem
                {
                    Id = id,
                    Depth = 0,
                    ParentCategoryId = null,
                }));
            allCategoryIds.AddRange(await GetChildCategoriesAsync(ids));

            // Remove categories in descending order by depth to avoid foreign key constraint violations
            foreach (var depthGroup in allCategoryIds.GroupBy(x => x.Depth).OrderByDescending(x => x.Key))
            {
                var categoryIdsToRemove = depthGroup.Select(x => x.Id).ToList();

                // Remove all products that belong to the categories being removed
                var itemIds = await Items
                    .Where(i => categoryIdsToRemove.Contains(i.CategoryId))
                    .Select(i => i.Id)
                    .ToListAsync();

                await RemoveItemsInternalAsync(itemIds);

                // Remove categories
                await _rawDatabaseCommand.RemoveCategoriesAsync(DbContext, categoryIdsToRemove);
            }
        }

        /// <summary>
        /// Public method to remove catalogs with transaction management.
        /// Uses ExecutionStrategy for compatibility with retry logic.
        /// </summary>
        public virtual async Task RemoveCatalogsAsync(IList<string> ids)
        {
            if (ids.IsNullOrEmpty())
            {
                return;
            }

            await ExecuteInTransactionWithTimeoutAsync(async () =>
            {
                await _rawDatabaseCommand.AcquireRemoveCatalogsLockAsync(DbContext);

                // remove products from catalog root
                var itemIds = await Items
                    .Where(i => i.CategoryId == null && ids.Contains(i.CatalogId))
                    .Select(i => i.Id)
                    .ToListAsync();

                await RemoveItemsInternalAsync(itemIds);

                // Load only root categories of catalogs to remove them recursively
                var categoryIds = await Categories
                    .Where(c => c.ParentCategoryId == null && ids.Contains(c.CatalogId))
                    .Select(c => c.Id)
                    .ToListAsync();

                await RemoveCategoriesInternalAsync(categoryIds);

                // Remove the remaining products of the catalogs: products whose CatalogId points to the catalog
                // but whose CategoryId points to a category of another catalog (e.g. created by an import).
                // They are not removed by the steps above and would break the catalog removal (FK_Item_Catalog_CatalogId).
                var orphanItemIds = await Items
                    .Where(i => ids.Contains(i.CatalogId))
                    .Select(i => i.Id)
                    .ToListAsync();

                await RemoveItemsInternalAsync(orphanItemIds);

                // Remove catalogs
                await _rawDatabaseCommand.RemoveCatalogsAsync(DbContext, ids);
            });
        }

        /// <summary>
        /// Delete all existing property values that belong to given property.
        /// Because PropertyValue table doesn't have a foreign key to Property table by design,
        /// we use columns Name and TargetType to find values that reference the deleting property.
        /// </summary>
        /// <param name="propertyId"></param>
        public virtual async Task RemoveAllPropertyValuesAsync(string propertyId)
        {
            var strategy = DbContext.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await DbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

                var properties = await GetPropertiesByIdsAsync([propertyId]);

                var catalogProperty = properties.FirstOrDefault(x => x.TargetType.EqualsIgnoreCase(nameof(PropertyType.Catalog)));
                var categoryProperty = properties.FirstOrDefault(x => x.TargetType.EqualsIgnoreCase(nameof(PropertyType.Category)));

                var itemProperty = properties.FirstOrDefault(x =>
                    x.TargetType.EqualsIgnoreCase(nameof(PropertyType.Product)) ||
                    x.TargetType.EqualsIgnoreCase(nameof(PropertyType.Variation)));

                await _rawDatabaseCommand.RemoveAllPropertyValuesAsync(DbContext, catalogProperty, categoryProperty, itemProperty);

                await transaction.CommitAsync();
            });
        }

        /// <summary>
        /// Executes the specified operation in a transaction with extended timeout (15 minutes).
        /// Uses ExecutionStrategy for compatibility with retry logic.
        /// </summary>
        /// <remarks>
        /// The operation can run more than once: on SQL Server, a deadlock victim is repeated. The same is true for the methods
        /// that the operation calls, including overrides of <see cref="RemoveItemsInternalAsync"/> and <see cref="RemoveCategoriesInternalAsync"/>.
        /// The transaction is rolled back before each repeat, but the change tracker is not cleared. An entity saved by the failed attempt
        /// is tracked as unchanged, so the next attempt does not save it again. Load such entities in a new context, or use ExecuteUpdate or raw SQL.
        /// </remarks>
        protected virtual async Task ExecuteInTransactionWithTimeoutAsync(Func<Task> operation, int? timeoutInSeconds = null)
        {
            var strategy = _rawDatabaseCommand.CreateDeleteExecutionStrategy(DbContext);
            var attempt = 0;

            await strategy.ExecuteAsync(async () =>
            {
                // Increase timeout for heavy delete operations (15 minutes)
                var previousTimeout = DbContext.Database.GetCommandTimeout();
                DbContext.Database.SetCommandTimeout(timeoutInSeconds ?? _commandTimeoutInSeconds);

                try
                {
                    await using var transaction = await DbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

                    await _rawDatabaseCommand.PrepareDeleteTransactionAsync(DbContext, attempt++);
                    await operation();
                    await transaction.CommitAsync();
                }
                finally
                {
                    DbContext.Database.SetCommandTimeout(previousTimeout);
                }
            });
        }

        /// <summary>
        /// Searches associations by specific search criteria.
        /// </summary>
        /// <param name="criteria"></param>
        /// <returns>Returns SearchResult total count and items.</returns>
        public virtual Task<GenericSearchResult<AssociationEntity>> SearchAssociations(ProductAssociationSearchCriteria criteria)
        {
            return _rawDatabaseCommand.SearchAssociations(DbContext, criteria);
        }

        /// <summary>
        /// Returns requested category and all its parent categories to the root (up the hierarchy tree) in a plain list.
        /// Also loads all dependencies for said categories.
        /// </summary>
        public virtual async Task<IList<CategoryEntity>> SearchCategoriesHierarchyAsync(string categoryId)
        {
            var result = await _rawDatabaseCommand.SearchCategoriesHierarchyAsync(DbContext, categoryId);

            if (result.Any())
            {
                await Images
                    .Where(x => x.CategoryId == categoryId)
                    .LoadAsync();

                await PropertyValues
                    .Include(x => x.DictionaryItem.DictionaryItemValues)
                    .Where(x => x.CategoryId == categoryId)
                    .AsSplitQuery()
                    .LoadAsync();

                await CategoryDescriptions
                    .Where(x => x.CategoryId == categoryId)
                    .LoadAsync();

                var categoryIds = result.Select(x => x.Id).ToList();

                await CategoryLinks
                    .Where(x => categoryIds.Contains(x.TargetCategoryId) || categoryIds.Contains(x.SourceCategoryId))
                    .LoadAsync();

                var categoryPropertiesIds = await Properties
                    .Where(x => categoryIds.Contains(x.CategoryId))
                    .Select(x => x.Id)
                    .ToListAsync();

                await GetPropertiesByIdsAsync(categoryPropertiesIds);

                //get all possible unique category seo infos
                await SeoInfos
                    .Where(x => categoryIds.Contains(x.CategoryId))
                    .LoadAsync();
            }

            return result;
        }

        public async Task<IList<MeasureEntity>> GetMeasuresByIdsAsync(IList<string> ids)
        {
            var measures = await Measures
                .Where(x => ids.Contains(x.Id))
                .ToListAsync();

            if (measures.Count > 0)
            {
                var existingIds = measures.Select(x => x.Id).ToList();

                await MeasureUnits
                    .Include(x => x.LocalizedNames)
                    .Include(x => x.LocalizedSymbols)
                    .Where(x => existingIds.Contains(x.MeasureId))
                    .AsSplitQuery()
                    .LoadAsync();
            }

            return measures;
        }

        public virtual async Task<IList<AutomaticLinkQueryEntity>> GetAutomaticLinkQueriesByIdsAsync(IList<string> ids, string responseGroup)
        {
            if (ids.IsNullOrEmpty())
            {
                return [];
            }

            return ids.Count == 1
                ? await AutomaticLinkQueries.Where(x => x.Id == ids.First()).ToListAsync()
                : await AutomaticLinkQueries.Where(x => ids.Contains(x.Id)).ToListAsync();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && DbContext != null)
            {
                DbContext.SavingChanges -= OnSavingChanges;
            }
            base.Dispose(disposing);
        }

        private void OnSavingChanges(object sender, SavingChangesEventArgs args)
        {
            var ctx = (DbContext)sender;
            var entries = ctx.ChangeTracker.Entries();

            foreach (var entry in entries)
            {
                if (entry.State == EntityState.Modified &&
                    IsOrphanedEntity(entry))
                {
                    entry.State = EntityState.Deleted;
                }
            }
        }

        protected virtual bool IsOrphanedEntity(EntityEntry entry)
        {
            return entry.Entity switch
            {
                AssociationEntity { ItemId: null, AssociatedItemId: null, AssociatedCategoryId: null } => true,
                AssetEntity { ItemId: null, CategoryId: null } => true,
                CategoryItemRelationEntity { ItemId: null, CategoryId: null, CatalogId: null } => true,
                CategoryRelationEntity { SourceCategoryId: null, TargetCatalogId: null, TargetCategoryId: null } => true,
                ImageEntity { ItemId: null, CategoryId: null } => true,
                Property { CatalogId: null, CategoryId: null } => true,
                PropertyValueEntity { ItemId: null, CategoryId: null, CatalogId: null, DictionaryItemId: null } => true,
                SeoInfoEntity { ItemId: null, CategoryId: null, CatalogId: null } => true,
                ProductConfigurationOptionEntity { SectionId: null, ProductId: null } => true,
                _ => false,
            };
        }
    }
}
