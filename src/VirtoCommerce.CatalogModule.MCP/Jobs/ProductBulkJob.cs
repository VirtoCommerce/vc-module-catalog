using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Jobs;

namespace VirtoCommerce.CatalogModule.MCP.Jobs;

// What the jobs of the bulk product tools, save_products and the product actions, share around their own batches: the
// list the approved change names, the users the job runs as with the store as each sees it, and the result recorded
// before each progress report.
public abstract class ProductBulkJob(IMcpPendingChangeService pendingChangeService, JobUserPrincipals principals, CatalogAccess access)
{
    // The user the change runs as, the approver, and the requester of a change another user approved (null otherwise), each
    // with the store as they see it. The store's catalogs are worked out once for the run: the requester's view and every
    // batch take the user's.
    protected virtual async Task<(ClaimsPrincipal User, CatalogStoreView View, ClaimsPrincipal Requester, CatalogStoreView RequesterView)> SignInAsync(
        ProductJobPayload payload)
    {
        var user = await principals.CreateAsync(payload.UserId)
            ?? throw new InvalidOperationException("The user the change runs as no longer exists or is locked out.");
        var requester = await principals.CreateRequesterAsync(payload.RequesterId, payload.UserId);
        var view = await access.GetStoreViewAsync(user, payload.StoreId);
        var requesterView = requester == null ? null : await access.GetStoreViewAsync(requester, payload.StoreId, view.StoreCatalogs);

        return (user, view, requester, requesterView);
    }

    // A list argument of the approved change, each item copied. what: whose list it is, as the failure names it, such as
    // "rows the job saves".
    protected virtual async Task<IList<JsonElement>> GetChangeListAsync(string pendingChangeId, string name, string what)
    {
        var change = await pendingChangeService.GetByIdAsync(pendingChangeId)
            ?? throw new InvalidOperationException($"The approved change '{pendingChangeId}' whose {what} was not found.");

        using var arguments = JsonDocument.Parse(change.Arguments);

        return arguments.RootElement.GetProperty(name).EnumerateArray().Select(x => x.Clone()).ToList();
    }

    // The result first, then the progress: a progress save writes the result recorded so far.
    protected static async Task ReportAsync(IJobExecutionContext context, object result, int processedCount, int totalCount, string message,
        CancellationToken cancellationToken)
    {
        await SetResultAsync(context, result, cancellationToken);
        await context.Progress.Report(new JobProgressInfo { ProcessedCount = processedCount, TotalCount = totalCount, Message = message }, cancellationToken);
    }

    protected static async Task SetResultAsync(IJobExecutionContext context, object result, CancellationToken cancellationToken)
    {
        if (context is IMcpJobResultContext results)
        {
            await results.SetResultAsync(result, cancellationToken);
        }
    }
}
