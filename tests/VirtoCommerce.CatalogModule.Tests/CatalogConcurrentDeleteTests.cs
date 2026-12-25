using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using VirtoCommerce.CatalogModule.Data.Model;
using VirtoCommerce.CatalogModule.Data.MySql;
using VirtoCommerce.CatalogModule.Data.PostgreSql;
using VirtoCommerce.CatalogModule.Data.Repositories;
using VirtoCommerce.CatalogModule.Data.SqlServer;
using Xunit;

namespace VirtoCommerce.CatalogModule.Tests;

public class CatalogConcurrentDeleteTests
{
    private const int DeadlockVictim = 1205;
    private const int CommandTimeout = -2;
    private const string UnusedConnectionString = "Server=unused;Database=unused";

    [Fact]
    public void CreateDeleteExecutionStrategy_SqlServerWithoutRetries_RetriesDeadlocks()
    {
        using var dbContext = CreateSqlServerContext(UnusedConnectionString);

        var strategy = new SqlServerCatalogRawDatabaseCommand().CreateDeleteExecutionStrategy(dbContext);

        strategy.Should().BeOfType<SqlServerDeadlockRetryingExecutionStrategy>();
    }

    [Fact]
    public void CreateDeleteExecutionStrategy_SqlServerWithConfiguredRetries_KeepsConfiguredStrategy()
    {
        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer(UnusedConnectionString, x => x.EnableRetryOnFailure())
            .Options;
        using var dbContext = new CatalogDbContext(options);

        var strategy = new SqlServerCatalogRawDatabaseCommand().CreateDeleteExecutionStrategy(dbContext);

        strategy.Should().BeOfType<SqlServerRetryingExecutionStrategy>();
    }

    [Theory]
    [InlineData(typeof(MySqlCatalogRawDatabaseCommand))]
    [InlineData(typeof(PostgreSqlCatalogRawDatabaseCommand))]
    public async Task OtherProviders_KeepConfiguredStrategyAndDoNotLock(Type commandType)
    {
        var command = (ICatalogRawDatabaseCommand)Activator.CreateInstance(commandType)!;

        // The context has no database to connect to, so any command that the provider sends fails the test
        await using var dbContext = CreateSqlServerContext(UnusedConnectionString);

        var strategy = command.CreateDeleteExecutionStrategy(dbContext);
        var prepareTask = command.PrepareDeleteTransactionAsync(dbContext, attempt: 0);
        var lockTask = command.AcquireRemoveCatalogsLockAsync(dbContext);

        strategy.Should().BeOfType(dbContext.Database.CreateExecutionStrategy().GetType());
        prepareTask.IsCompletedSuccessfully.Should().BeTrue();
        lockTask.IsCompletedSuccessfully.Should().BeTrue();
        await Task.WhenAll(prepareTask, lockTask);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeadlockStrategy_DeadlockVictim_RepeatsOperation(bool wrapped)
    {
        await using var dbContext = CreateSqlServerContext(UnusedConnectionString);
        var strategy = new SqlServerDeadlockRetryingExecutionStrategy(dbContext);
        var calls = 0;

        await strategy.ExecuteAsync(() =>
        {
            calls++;

            if (calls == 1)
            {
                var exception = CreateSqlException(DeadlockVictim);
                throw wrapped ? new InvalidOperationException("Likely due to a transient failure.", exception) : exception;
            }

            return Task.CompletedTask;
        });

        calls.Should().Be(2);
    }

    [Fact]
    public async Task DeadlockStrategy_OtherError_DoesNotRepeatOperation()
    {
        await using var dbContext = CreateSqlServerContext(UnusedConnectionString);
        var strategy = new SqlServerDeadlockRetryingExecutionStrategy(dbContext);
        var calls = 0;

        var act = () => strategy.ExecuteAsync(() =>
        {
            calls++;
            return Task.FromException(CreateSqlException(CommandTimeout));
        });

        await act.Should().ThrowAsync<SqlException>();
        calls.Should().Be(1);
    }

    /// <summary>
    /// Requires SQL Server. To configure:
    /// <c>dotnet user-secrets set "CatalogTests:SqlServer" "CONNECTION_STRING"</c> or the <c>CatalogTests__SqlServer</c> environment variable.
    /// The test creates a temporary database and deletes it.
    /// </summary>
    [Theory]
    [InlineData("catalogs")]
    [InlineData("categories")]
    [InlineData("products")]
    [Trait("Category", "IntegrationTest")]
    public async Task Remove_UnrelatedCatalogsInParallel_DoesNotFail(string target)
    {
        const int workersCount = 8;
        const int catalogsPerWorker = 6;

        var connectionString = new ConfigurationBuilder()
            .AddUserSecrets<CatalogConcurrentDeleteTests>()
            .AddEnvironmentVariables()
            .Build()["CatalogTests:SqlServer"];

        Assert.SkipWhen(string.IsNullOrEmpty(connectionString), "The SQL Server connection string is not configured.");

        connectionString = new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = $"CatalogTests_{Guid.NewGuid():N}",
        }.ConnectionString;

        await using var setupContext = CreateSqlServerContext(connectionString);

        try
        {
            await setupContext.Database.MigrateAsync(TestContext.Current.CancellationToken);

            // Act
            await Task.WhenAll(Enumerable.Range(0, workersCount).Select(async _ =>
            {
                for (var i = 0; i < catalogsPerWorker; i++)
                {
                    var (catalogId, categoryId, itemIds) = await CreateCatalogAsync(connectionString);

                    await using var dbContext = CreateSqlServerContext(connectionString);
                    using var repository = new CatalogRepositoryImpl(dbContext, new SqlServerCatalogRawDatabaseCommand());

                    await (target switch
                    {
                        "catalogs" => repository.RemoveCatalogsAsync([catalogId]),
                        "categories" => repository.RemoveCategoriesAsync([categoryId]),
                        _ => repository.RemoveItemsAsync(itemIds),
                    });
                }
            }));

            // Assert
            const int createdCount = workersCount * catalogsPerWorker;
            var catalogsCount = await setupContext.Set<CatalogEntity>().CountAsync(TestContext.Current.CancellationToken);
            var categoriesCount = await setupContext.Set<CategoryEntity>().CountAsync(TestContext.Current.CancellationToken);
            var itemsCount = await setupContext.Set<ItemEntity>().CountAsync(TestContext.Current.CancellationToken);
            catalogsCount.Should().Be(target == "catalogs" ? 0 : createdCount);
            categoriesCount.Should().Be(target == "products" ? createdCount : 0);
            itemsCount.Should().Be(target == "categories" ? createdCount : 0); // the product in the catalog root stays
        }
        finally
        {
            await setupContext.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private static CatalogDbContext CreateSqlServerContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer(connectionString, x => x.MigrationsAssembly(typeof(SqlServerDataAssemblyMarker).Assembly.GetName().Name))
            .Options;

        return new CatalogDbContext(options);
    }

    private static async Task<(string CatalogId, string CategoryId, string[] ItemIds)> CreateCatalogAsync(string connectionString)
    {
        await using var dbContext = CreateSqlServerContext(connectionString);

        var catalog = new CatalogEntity { Id = NewId(), Name = "Catalog", DefaultLanguage = "en-US" };
        catalog.CatalogLanguages.Add(new CatalogLanguageEntity { Id = NewId(), Language = "en-US" });
        catalog.Properties.Add(new PropertyEntity { Id = NewId(), Name = "Brand", TargetType = "Product" });
        dbContext.Add(catalog);

        var category = new CategoryEntity { Id = NewId(), Code = NewId(), Name = "Category", CatalogId = catalog.Id };
        category.CategoryPropertyValues.Add(new PropertyValueEntity { Id = NewId(), Name = "Kind", ShortTextValue = "Value" });
        dbContext.Add(category);

        string[] itemIds = [NewId(), NewId()];
        foreach (var (itemId, categoryId) in itemIds.Zip([null, category.Id]))
        {
            var item = new ItemEntity { Id = itemId, Code = NewId(), Name = "Item", CatalogId = catalog.Id, CategoryId = categoryId };
            item.ItemPropertyValues.Add(new PropertyValueEntity { Id = NewId(), Name = "Brand", ShortTextValue = "Value" });
            item.Images.Add(new ImageEntity { Id = NewId(), Url = "/image.png", Name = "Image" });
            dbContext.Add(item);
        }

        await dbContext.SaveChangesAsync();

        return (catalog.Id, category.Id, itemIds);
    }

    private static string NewId()
    {
        return Guid.NewGuid().ToString();
    }

    /// <summary>
    /// SqlException has no public constructor.
    /// </summary>
    internal static SqlException CreateSqlException(int number)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

        var errorConstructor = typeof(SqlError).GetConstructors(flags).OrderBy(x => x.GetParameters().Length).First();
        var errorArguments = errorConstructor.GetParameters().Select(x => x.Name == "infoNumber" ? number : GetDefaultValue(x.ParameterType)).ToArray();
        var error = errorConstructor.Invoke(errorArguments);

        var errors = Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
        typeof(SqlErrorCollection).GetMethod("Add", flags)!.Invoke(errors, [error]);

        var factory = typeof(SqlException).GetMethod("CreateException", flags, [typeof(SqlErrorCollection), typeof(string)])!;

        return (SqlException)factory.Invoke(null, [errors, string.Empty]);
    }

    private static object GetDefaultValue(Type type)
    {
        return type.IsValueType ? Activator.CreateInstance(type) : type == typeof(string) ? string.Empty : null;
    }
}
