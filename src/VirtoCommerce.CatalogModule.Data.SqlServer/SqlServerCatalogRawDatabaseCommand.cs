using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Data.Extensions;
using VirtoCommerce.CatalogModule.Data.Model;
using VirtoCommerce.CatalogModule.Data.Repositories;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Data.Extensions;

namespace VirtoCommerce.CatalogModule.Data.SqlServer
{
    public class SqlServerCatalogRawDatabaseCommand : ICatalogRawDatabaseCommand
    {
        private const int _batchSize = 500;
        private const int _lowPriorityDeleteAttempts = 3;

        public async Task<IList<string>> GetAllChildrenCategoriesIdsAsync(CatalogDbContext dbContext, IList<string> categoryIds)
        {
            var result = await GetChildCategoriesAsync(dbContext, categoryIds);

            return result.Select(x => x.Id).ToList();
        }

        public virtual async Task<IList<CategoryHierarchyItem>> GetChildCategoriesAsync(CatalogDbContext dbContext, IList<string> categoryIds)
        {
            if (categoryIds.IsNullOrEmpty())
            {
                return Array.Empty<CategoryHierarchyItem>();
            }

            var result = new List<CategoryHierarchyItem>();

            const string commandTemplate =
                """
                WITH CategoryHierarchy AS (
                    SELECT a.Id, a.ParentCategoryId, 0 AS Depth FROM Category a
                        WHERE a.Id IN ({0})
                    UNION ALL
                    SELECT c.Id, c.ParentCategoryId, ch.Depth + 1 FROM Category c
                        INNER JOIN CategoryHierarchy ch ON c.ParentCategoryId = ch.Id
                )
                SELECT Id, ParentCategoryId, Depth FROM CategoryHierarchy WHERE Id NOT IN ({0})
                """;

            foreach (var idsPage in categoryIds.Paginate(_batchSize))
            {
                var getAllChildrenCategoriesCommand = CreateCommand(commandTemplate, idsPage);
                var batchResult = await dbContext.ExecuteEntityArrayAsync<CategoryHierarchyItem>(getAllChildrenCategoriesCommand.Text, getAllChildrenCategoriesCommand.Parameters.ToArray());

                if (!batchResult.IsNullOrEmpty())
                {
                    result.AddRange(batchResult);
                }
            }

            return result;
        }

        public virtual async Task<IList<string>> GetAllSeoDuplicatesIdsAsync(CatalogDbContext dbContext)
        {
            const string commandTemplate =
                """
                WITH cte AS (
                    SELECT
                        Id,
                        Keyword,
                        StoreId,
                        ROW_NUMBER() OVER ( PARTITION BY Keyword, StoreId ORDER BY StoreId) row_num
                    FROM CatalogSeoInfo
                )
                SELECT Id FROM cte
                WHERE row_num > 1
                """;

            var command = CreateCommand(commandTemplate, []);
            var result = await dbContext.ExecuteArrayAsync<string>(command.Text, command.Parameters.ToArray());

            return result ?? [];
        }

        public virtual async Task RemoveAllPropertyValuesAsync(CatalogDbContext dbContext, PropertyEntity catalogProperty, PropertyEntity categoryProperty, PropertyEntity itemProperty)
        {
            if (catalogProperty != null)
            {
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                     DELETE PV FROM PropertyValue PV
                     INNER JOIN Catalog C ON C.Id = PV.CatalogId AND C.Id = {catalogProperty.CatalogId}
                     WHERE PV.Name = {catalogProperty.Name}
                     """);
            }
            if (categoryProperty != null)
            {
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                     DELETE PV FROM PropertyValue PV
                     INNER JOIN Category C ON C.Id = PV.CategoryId AND C.CatalogId = {categoryProperty.CatalogId}
                     WHERE PV.Name = {categoryProperty.Name}
                     """);
            }
            if (itemProperty != null)
            {
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                     DELETE PV FROM PropertyValue PV
                     INNER JOIN Item I ON I.Id = PV.ItemId AND I.CatalogId = {itemProperty.CatalogId}
                     WHERE PV.Name = {itemProperty.Name}
                     """);
            }
        }

        public virtual async Task RemoveCatalogsAsync(CatalogDbContext dbContext, IList<string> ids)
        {
            if (ids.IsNullOrEmpty())
            {
                return;
            }

            const string commandTemplate =
                """
                DELETE FROM CatalogLanguage WHERE CatalogId IN ({0})
                DELETE FROM CategoryRelation WHERE TargetCatalogId IN ({0})
                DELETE FROM CategoryItemRelation WHERE CatalogId IN ({0})
                DELETE FROM PropertyValue WHERE CatalogId IN ({0})
                DELETE FROM Property WHERE CatalogId IN ({0})
                DELETE FROM Catalog WHERE Id IN ({0})
                """;

            foreach (var idsPage in ids.Paginate(_batchSize))
            {
                await ExecuteSqlQueryAsync(dbContext, commandTemplate, idsPage);
            }
        }

        public virtual async Task RemoveCategoriesAsync(CatalogDbContext dbContext, IList<string> ids)
        {
            if (ids.IsNullOrEmpty())
            {
                return;
            }

            const string commandTemplate =
                """
                DELETE FROM CatalogSeoInfo WHERE CategoryId IN ({0})
                DELETE FROM CatalogImage WHERE CategoryId IN ({0})
                DELETE FROM PropertyValue WHERE CategoryId IN ({0})
                DELETE CR FROM CategoryRelation CR INNER JOIN Category C ON C.Id = CR.SourceCategoryId OR C.Id = CR.TargetCategoryId WHERE C.Id IN ({0})
                DELETE FROM CategoryItemRelation WHERE CategoryId IN ({0})
                DELETE FROM Association WHERE AssociatedCategoryId IN ({0})
                DELETE FROM Property WHERE CategoryId IN ({0})
                DELETE FROM CategoryDescription WHERE CategoryId IN ({0})
                DELETE FROM Category WHERE Id IN ({0})
                """;

            foreach (var idsPage in ids.Paginate(_batchSize))
            {
                await ExecuteSqlQueryAsync(dbContext, commandTemplate, idsPage);
            }
        }

        public async Task RemoveItemsAsync(CatalogDbContext dbContext, IList<string> itemIds)
        {
            if (itemIds.IsNullOrEmpty())
            {
                return;
            }

            const string commandTemplate =
                """
                DELETE SEO FROM CatalogSeoInfo SEO INNER JOIN Item I ON I.Id = SEO.ItemId
                WHERE I.Id IN ({0}) OR I.ParentId IN ({0})

                DELETE CR FROM CategoryItemRelation  CR INNER JOIN Item I ON I.Id = CR.ItemId
                WHERE I.Id IN ({0}) OR I.ParentId IN ({0})

                DELETE CI FROM CatalogImage CI INNER JOIN Item I ON I.Id = CI.ItemId
                WHERE I.Id IN ({0})  OR I.ParentId IN ({0})

                DELETE CA FROM CatalogAsset CA INNER JOIN Item I ON I.Id = CA.ItemId
                WHERE I.Id IN ({0}) OR I.ParentId IN ({0})

                DELETE PV FROM PropertyValue PV INNER JOIN Item I ON I.Id = PV.ItemId
                WHERE I.Id IN ({0}) OR I.ParentId IN ({0})

                DELETE ER FROM EditorialReview ER INNER JOIN Item I ON I.Id = ER.ItemId
                WHERE I.Id IN ({0}) OR I.ParentId IN ({0})

                DELETE A FROM Association A INNER JOIN Item I ON I.Id = A.ItemId
                WHERE I.Id IN ({0}) OR I.ParentId IN ({0})

                DELETE A FROM Association A INNER JOIN Item I ON I.Id = A.AssociatedItemId
                WHERE I.Id IN ({0}) OR I.ParentId IN ({0})

                DELETE FROM ProductConfigurationOption WHERE ProductId IN ({0})

                DELETE FROM Item WHERE ParentId IN ({0})

                DELETE FROM Item WHERE Id IN ({0})
                """;

            foreach (var idsPage in itemIds.Paginate(_batchSize))
            {
                await ExecuteSqlQueryAsync(dbContext, commandTemplate, idsPage);
            }
        }

        public virtual IExecutionStrategy CreateDeleteExecutionStrategy(CatalogDbContext dbContext)
        {
            var strategy = dbContext.Database.CreateExecutionStrategy();

            // Keep the strategy that is configured to retry, it handles deadlocks too
            return strategy.RetriesOnFailure
                ? strategy
                : new SqlServerDeadlockRetryingExecutionStrategy(dbContext);
        }

        /// <summary>
        /// Makes the delete transaction the deadlock victim instead of a concurrent insert or update, because only the delete is retried.
        /// After several attempts, the priority is normal again, so that a long delete is not rolled back forever.
        /// </summary>
        public virtual Task PrepareDeleteTransactionAsync(CatalogDbContext dbContext, int attempt)
        {
            // The priority belongs to the session, not to the transaction. The connection pool resets it when the connection is reused,
            // but if the caller opened the connection, the priority stays until the caller closes it.
            return attempt < _lowPriorityDeleteAttempts
                ? dbContext.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY LOW")
                : dbContext.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY NORMAL");
        }

        /// <summary>
        /// Queues the transactions that remove catalogs. Without the queue they deadlock on the key-range locks of cascading foreign keys
        /// (see <see cref="SqlServerDeadlockRetryingExecutionStrategy"/>), and a concurrent insert can be chosen as the victim.
        /// Removing products and categories does not wait in the queue.
        /// </summary>
        public virtual Task AcquireRemoveCatalogsLockAsync(CatalogDbContext dbContext)
        {
            // The lock is released when the transaction ends. The command timeout limits the waiting time.
            const string commandText =
                """
                DECLARE @result int;
                EXEC @result = sp_getapplock
                    @Resource = 'VirtoCommerce.Catalog.RemoveCatalogs',
                    @LockMode = 'Exclusive',
                    @LockOwner = 'Transaction',
                    @LockTimeout = -1;
                IF @result < 0
                    THROW 51000, 'Cannot acquire the lock to remove catalogs.', 1;
                """;

            return dbContext.Database.ExecuteSqlRawAsync(commandText);
        }

        public virtual async Task<GenericSearchResult<AssociationEntity>> SearchAssociations(CatalogDbContext dbContext, ProductAssociationSearchCriteria criteria)
        {
            var result = new GenericSearchResult<AssociationEntity>();

            var countSqlCommand = CreateCommand(GetAssociationsCountSqlCommandText(criteria), criteria.ObjectIds);
            var querySqlCommand = CreateCommand(GetAssociationsQuerySqlCommandText(criteria), criteria.ObjectIds);

            var commands = new List<Command> { countSqlCommand };

            if (criteria.Take > 0)
            {
                commands.Add(querySqlCommand);
                querySqlCommand.Parameters.Add(new SqlParameter("@skip", criteria.Skip));
                querySqlCommand.Parameters.Add(new SqlParameter("@take", criteria.Take));
            }

            if (!string.IsNullOrEmpty(criteria.Group))
            {
                commands.ForEach(x => x.Parameters.Add(new SqlParameter("@group", criteria.Group)));
            }

            if (!criteria.Tags.IsNullOrEmpty())
            {
                commands.ForEach(x => AddArrayParameters(x, "@tags", criteria.Tags));
            }

            if (!string.IsNullOrEmpty(criteria.Keyword))
            {
                var wildcardKeyword = $"%{criteria.Keyword}%";
                commands.ForEach(x => x.Parameters.Add(new SqlParameter("@keyword", wildcardKeyword)));
            }

            if (!criteria.AssociatedObjectIds.IsNullOrEmpty())
            {
                commands.ForEach(x => AddArrayParameters(x, "@associatedObjectIds", criteria.AssociatedObjectIds));
            }

            result.TotalCount = await dbContext.ExecuteScalarAsync<int>(countSqlCommand.Text, countSqlCommand.Parameters.ToArray());
            result.Results = criteria.Take > 0
                ? await dbContext.Set<AssociationEntity>().FromSqlRaw(querySqlCommand.Text, querySqlCommand.Parameters.ToArray()).ToListAsync()
                : [];

            return result;
        }

        public virtual async Task<IList<CategoryEntity>> SearchCategoriesHierarchyAsync(CatalogDbContext dbContext, string categoryId)
        {
            const string commandTemplate =
                """
                WITH CategoryParents AS
                (
                    SELECT *
                    FROM Category
                    WHERE Id = @categoryId
                    UNION ALL
                    SELECT c.*
                    FROM Category c, CategoryParents cp
                    where c.Id = cp.ParentCategoryId
                )
                SELECT *
                FROM CategoryParents
                """;

            var categoryIdParam = new SqlParameter("@categoryId", categoryId);
            var result = await dbContext.Set<CategoryEntity>().FromSqlRaw(commandTemplate, categoryIdParam).ToListAsync();

            return result;
        }

        protected virtual string GetAssociationsCountSqlCommandText(ProductAssociationSearchCriteria criteria)
        {
            var command = new StringBuilder();

            command.Append(
                """
                ;WITH Association_CTE AS
                (
                    SELECT
                         a.Id,
                         a.AssociationType,
                         a.Priority,
                         a.ItemId,
                         a.CreatedDate,
                         a.ModifiedDate,
                         a.CreatedBy,
                         a.ModifiedBy,
                         a.AssociatedItemId,
                         a.AssociatedCategoryId,
                         a.Tags,
                         a.Quantity,
                         a.OuterId
                    FROM Association a
                """
            );

            AddAssociationsSearchCriteraToCommand(command, criteria);

            command.Append(
                """
                ), Category_CTE AS
                (
                    SELECT AssociatedCategoryId Id, AssociatedCategoryId, Id AssociationId
                    FROM Association_CTE
                    WHERE AssociatedCategoryId IS NOT NULL
                    UNION ALL
                    SELECT c.Id, cte.AssociatedCategoryId, cte.AssociationId
                    FROM Category c
                    INNER JOIN Category_CTE cte ON c.ParentCategoryId = cte.Id
                ),
                Item_CTE AS
                (
                    SELECT
                        CONVERT(nvarchar(64), newid()) as Id,
                        a.AssociationType,
                        a.Priority,
                        a.ItemId,
                        a.CreatedDate,
                        a.ModifiedDate,
                        a.CreatedBy,
                        a.ModifiedBy,
                        i.Id AssociatedItemId,
                        a.AssociatedCategoryId,
                        a.Tags,
                        a.Quantity,
                        a.OuterId
                    FROM Category_CTE cat
                    LEFT JOIN Item i ON cat.Id = i.CategoryId
                    LEFT JOIN Association a ON cat.AssociationId = a.Id
                    WHERE i.ParentId IS NULL
                    UNION
                    SELECT * FROM Association_CTE
                )
                SELECT COUNT(*) FROM Item_CTE WHERE AssociatedItemId IS NOT NULL
                """);

            return command.ToString();
        }

        protected virtual string GetAssociationsQuerySqlCommandText(ProductAssociationSearchCriteria criteria)
        {
            var command = new StringBuilder();

            command.Append(
                """
                ;WITH Association_CTE AS
                (
                    SELECT
                         a.Id,
                         a.AssociationType,
                         a.Priority,
                         a.ItemId,
                         a.CreatedDate,
                         a.ModifiedDate,
                         a.CreatedBy,
                         a.ModifiedBy,
                         a.AssociatedItemId,
                         a.AssociatedCategoryId,
                         a.Tags,
                         a.Quantity,
                         a.OuterId
                    FROM Association a
                """
            );

            AddAssociationsSearchCriteraToCommand(command, criteria);

            command.Append(
                """
                ), Category_CTE AS
                (
                    SELECT AssociatedCategoryId Id, AssociatedCategoryId, Id AssociationId
                    FROM Association_CTE
                    WHERE AssociatedCategoryId IS NOT NULL
                    UNION ALL
                    SELECT c.Id, cte.AssociatedCategoryId, cte.AssociationId
                    FROM Category c
                    INNER JOIN Category_CTE cte ON c.ParentCategoryId = cte.Id
                ),
                Item_CTE AS
                (
                    SELECT
                        CONVERT(nvarchar(64), newid()) as Id,
                        a.AssociationType,
                        a.Priority,
                        a.ItemId,
                        a.CreatedDate,
                        a.ModifiedDate,
                        a.CreatedBy,
                        a.ModifiedBy,
                        i.Id AssociatedItemId,
                        a.AssociatedCategoryId,
                        a.Tags,
                        a.Quantity,
                        a.OuterId
                    FROM Category_CTE cat
                    LEFT JOIN Item i ON cat.Id = i.CategoryId
                    LEFT JOIN Association a ON cat.AssociationId = a.Id
                    WHERE i.ParentId IS NULL
                    UNION
                    SELECT * FROM Association_CTE
                )
                SELECT * FROM Item_CTE WHERE AssociatedItemId IS NOT NULL
                ORDER BY Priority
                OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY
                """);

            return command.ToString();
        }

        protected virtual void AddAssociationsSearchCriteraToCommand(StringBuilder command, ProductAssociationSearchCriteria criteria)
        {
            // join items to search by keyword
            if (!string.IsNullOrEmpty(criteria.Keyword))
            {
                command.Append(@"
                    LEFT JOIN Item i ON i.Id = a.AssociatedItemId
                ");
            }

            if (!criteria.ObjectIds.IsNullOrEmpty())
            {
                command.Append(@"
                    WHERE ItemId IN ({0})
                ");

                // search by associated product ids
                if (!criteria.AssociatedObjectIds.IsNullOrEmpty())
                {
                    command.Append("  AND a.AssociatedItemId in (@associatedObjectIds)");
                }
            }
            else
            {
                // search by associated product ids
                if (!criteria.AssociatedObjectIds.IsNullOrEmpty())
                {
                    command.Append("  WHERE a.AssociatedItemId in (@associatedObjectIds)");
                }
            }

            // search by association type
            if (!string.IsNullOrEmpty(criteria.Group))
            {
                command.Append("  AND AssociationType = @group");
            }

            // search by association tags
            if (!criteria.Tags.IsNullOrEmpty())
            {
                command.Append("  AND EXISTS( SELECT value FROM string_split(Tags, ';') WHERE value IN (@tags))");
            }

            // search by keyword
            if (!string.IsNullOrEmpty(criteria.Keyword))
            {
                command.Append("  AND i.Name LIKE @keyword");
            }
        }

        protected virtual Task<int> ExecuteSqlQueryAsync(CatalogDbContext dbContext, string commandTemplate, IEnumerable<string> parameterValues)
        {
            var command = CreateCommand(commandTemplate, parameterValues);
            return dbContext.Database.ExecuteSqlRawAsync(command.Text, command.Parameters.ToArray());
        }

        protected virtual Command CreateCommand(string commandTemplate, IEnumerable<string> parameterValues)
        {
            if (!parameterValues.IsNullOrEmpty())
            {
                var parameters = parameterValues.Select((v, i) => new SqlParameter($"@p{i}", v)).ToArray();
                var parameterNames = string.Join(",", parameters.Select(p => p.ParameterName));

                return new Command
                {
                    Text = string.Format(commandTemplate, parameterNames),
                    Parameters = parameters.OfType<object>().ToList(),
                };
            }

            return new Command
            {
                Text = commandTemplate,
            };
        }

        protected static SqlParameter[] AddArrayParameters<T>(Command cmd, string paramNameRoot, IEnumerable<T> values)
        {
            /* An array cannot be simply added as a parameter to a SqlCommand so we need to loop through things and add it manually.
             * Each item in the array will end up being it's own Microsoft.Data.SqlClient.SqlParameter so the return value for this must be used as part of the
             * IN statement in the CommandText.
             */
            var parameters = new List<SqlParameter>();
            var parameterNames = new List<string>();
            var paramNbr = 1;
            foreach (var value in values)
            {
                var paramName = $"{paramNameRoot}{paramNbr++}";
                parameterNames.Add(paramName);
                var p = new SqlParameter(paramName, value);
                cmd.Parameters.Add(p);
                parameters.Add(p);
            }
            cmd.Text = cmd.Text.Replace(paramNameRoot, string.Join(",", parameterNames));

            return parameters.ToArray();
        }

        protected class Command
        {
            public string Text { get; set; } = string.Empty;

            public IList<object> Parameters { get; set; } = new List<object>();
        }
    }
}
