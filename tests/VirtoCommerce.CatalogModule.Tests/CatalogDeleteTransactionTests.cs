using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using VirtoCommerce.CatalogModule.Data.Model;
using VirtoCommerce.CatalogModule.Data.Repositories;
using VirtoCommerce.CatalogModule.Data.SqlServer;
using Xunit;

namespace VirtoCommerce.CatalogModule.Tests;

/// <summary>
/// Checks how the repository runs a delete transaction, without a SQL Server:
/// transactions are real (SQLite in memory), SQL Server commands are recorded and not executed.
/// </summary>
public class CatalogDeleteTransactionTests
{
    private const int DeadlockVictim = 1205;
    private const int CallerTimeout = 42;
    private const int DeleteTimeout = 900;

    private const string Begin = "BEGIN";
    private const string Commit = "COMMIT";
    private const string LowPriority = "SET DEADLOCK_PRIORITY LOW";
    private const string NormalPriority = "SET DEADLOCK_PRIORITY NORMAL";
    private const string Lock = "LOCK";
    private const string Query = "QUERY";
    private const string Delete = "DELETE";

    [Fact]
    public async Task RemoveItemsAsync_DeadlockVictim_RepeatsWithLowThenNormalPriority()
    {
        var log = new CommandLog { FailuresCount = 4 };
        await using var dbContext = CreateContext(log);
        using var repository = new CatalogRepositoryImpl(dbContext, new RecordingCommand(log));

        await repository.RemoveItemsAsync(["item"]);

        log.Entries.Should().Equal(
            Begin, LowPriority, Delete,
            Begin, LowPriority, Delete,
            Begin, LowPriority, Delete,
            Begin, NormalPriority, Delete,
            Begin, NormalPriority, Delete, Commit);
    }

    [Fact]
    public async Task RemoveItemsAsync_AlwaysDeadlockVictim_StopsAfterSixRepeats()
    {
        var log = new CommandLog { FailuresCount = int.MaxValue };
        await using var dbContext = CreateContext(log);
        using var repository = new CatalogRepositoryImpl(dbContext, new RecordingCommand(log));

        var act = () => repository.RemoveItemsAsync(["item"]);

        await act.Should().ThrowAsync<RetryLimitExceededException>();
        log.Entries.Count(x => x == Delete).Should().Be(7);
        log.Entries.Should().NotContain(Commit);
    }

    [Fact]
    public async Task RemoveCatalogsAsync_DeadlockVictim_TakesLockFirstInEachAttempt()
    {
        var log = new CommandLog { FailuresCount = 1 };
        await using var dbContext = CreateContext(log);
        using var repository = new CatalogRepositoryImpl(dbContext, new RecordingCommand(log));

        await repository.RemoveCatalogsAsync(["catalog"]);

        log.Entries.Where(x => x != Query).Should().Equal(
            Begin, LowPriority, Lock, Delete,
            Begin, LowPriority, Lock, Delete, Commit);
        log.Entries.IndexOf(Query).Should().BeGreaterThan(log.Entries.IndexOf(Lock));
    }

    [Fact]
    public async Task RemoveCategoriesAsync_DoesNotWaitForCatalogs()
    {
        var log = new CommandLog();
        await using var dbContext = CreateContext(log);
        using var repository = new CatalogRepositoryImpl(dbContext, new RecordingCommand(log));

        await repository.RemoveCategoriesAsync(["category"]);

        log.Entries.Should().Equal(Begin, LowPriority, Query, Delete, Commit);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public async Task RemoveItemsAsync_DeadlockVictim_RestoresCommandTimeout(int failuresCount)
    {
        var log = new CommandLog { FailuresCount = failuresCount };
        await using var dbContext = CreateContext(log);
        using var repository = new CatalogRepositoryImpl(dbContext, new RecordingCommand(log));
        dbContext.Database.SetCommandTimeout(CallerTimeout);

        await Record.ExceptionAsync(() => repository.RemoveItemsAsync(["item"]));

        log.DeleteTimeouts.Should().HaveCountGreaterThan(1).And.OnlyContain(x => x == DeleteTimeout);
        dbContext.Database.GetCommandTimeout().Should().Be(CallerTimeout);
    }

    private static CatalogDbContext CreateContext(CommandLog log)
    {
        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlite("Data Source=:memory:")
            .AddInterceptors(new RecordingCommandInterceptor(log), new RecordingTransactionInterceptor(log))
            .Options;

        return new CatalogDbContext(options);
    }

    private sealed class CommandLog
    {
        public List<string> Entries { get; } = [];
        public List<int?> DeleteTimeouts { get; } = [];
        public int FailuresCount { get; set; }
    }

    private sealed class RecordingCommand(CommandLog log) : SqlServerCatalogRawDatabaseCommand
    {
        public override IExecutionStrategy CreateDeleteExecutionStrategy(CatalogDbContext dbContext)
        {
            base.CreateDeleteExecutionStrategy(dbContext).Should().BeOfType<SqlServerDeadlockRetryingExecutionStrategy>();

            return new NoDelayStrategy(dbContext);
        }

        public override Task<IList<CategoryHierarchyItem>> GetChildCategoriesAsync(CatalogDbContext dbContext, IList<string> categoryIds)
        {
            return Task.FromResult<IList<CategoryHierarchyItem>>([]);
        }

        protected override Task<int> ExecuteSqlQueryAsync(CatalogDbContext dbContext, string commandTemplate, IEnumerable<string> parameterValues)
        {
            log.Entries.Add(Delete);
            log.DeleteTimeouts.Add(dbContext.Database.GetCommandTimeout());

            return log.DeleteTimeouts.Count <= log.FailuresCount
                ? Task.FromException<int>(CatalogConcurrentDeleteTests.CreateSqlException(DeadlockVictim))
                : Task.FromResult(0);
        }
    }

    private sealed class NoDelayStrategy(DbContext context) : SqlServerDeadlockRetryingExecutionStrategy(context)
    {
        protected override TimeSpan? GetNextDelay(Exception lastException)
        {
            return base.GetNextDelay(lastException) is null ? null : TimeSpan.Zero;
        }
    }

    private sealed class RecordingCommandInterceptor(CommandLog log) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            log.Entries.Add(command.CommandText.Contains("sp_getapplock") ? Lock : command.CommandText);

            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(0));
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            log.Entries.Add(Query);

            // The repository reads only identifiers here
            var emptyTable = new DataTable();
            emptyTable.Columns.Add("Id", typeof(string));

            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(emptyTable.CreateDataReader()));
        }
    }

    private sealed class RecordingTransactionInterceptor(CommandLog log) : DbTransactionInterceptor
    {
        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            log.Entries.Add(Begin);

            return ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            log.Entries.Add(Commit);

            return Task.CompletedTask;
        }
    }
}
