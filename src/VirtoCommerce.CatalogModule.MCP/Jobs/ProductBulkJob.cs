using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.MCP.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Jobs;

namespace VirtoCommerce.CatalogModule.MCP.Jobs;

public abstract class ProductBulkJob(IMcpPendingChangeService pendingChangeService, IMcpUserPrincipalFactory principals, CatalogAccess access)
{
    // Requester: null unless another user approved the change. The store's catalogs are worked out once for the run.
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

    // Each item cloned: the document is disposed on return.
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
        await context.SetMcpJobResultAsync(result, cancellationToken);
        await context.Progress.Report(new JobProgressInfo { ProcessedCount = processedCount, TotalCount = totalCount, Message = message }, cancellationToken);
    }
}
