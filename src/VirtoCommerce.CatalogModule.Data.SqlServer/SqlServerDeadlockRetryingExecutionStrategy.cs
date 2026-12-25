using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace VirtoCommerce.CatalogModule.Data.SqlServer
{
    /// <summary>
    /// Repeats an operation that SQL Server has chosen as a deadlock victim. Other errors are not retried.
    /// </summary>
    /// <remarks>
    /// A delete from Item, Category or Catalog checks and cascades foreign keys. SQL Server does it under key-range locks
    /// at any isolation level, so the locks also cover neighboring index keys that belong to unrelated catalogs.
    /// The order of these locks depends on the data, so concurrent deletes can deadlock.
    /// </remarks>
    public class SqlServerDeadlockRetryingExecutionStrategy : ExecutionStrategy
    {
        private const int _deadlockVictimErrorNumber = 1205;
        private const int _maxRetryCount = 6;
        private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromSeconds(5);

        public SqlServerDeadlockRetryingExecutionStrategy(DbContext context)
            : base(context, _maxRetryCount, _maxRetryDelay)
        {
        }

        protected override bool ShouldRetryOn(Exception exception)
        {
            // The default SQL Server strategy wraps the errors that it considers transient
            for (var current = exception; current != null; current = current.InnerException)
            {
                if (current is SqlException { Number: _deadlockVictimErrorNumber })
                {
                    return true;
                }
            }

            return false;
        }
    }
}
