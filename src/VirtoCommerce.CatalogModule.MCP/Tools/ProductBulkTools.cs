using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.MCP.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CatalogModule.MCP.Tools;

// What the bulk product tools, save_products and the product actions, share around their own plans and previews: the
// store as the user sees it, the count of the call's list, the requester of a change another user approved, the refusal
// of a call that changes nothing, and the job an approved run queues with the change, the store and the users.
public abstract class ProductBulkTools(CatalogAccess access, IMcpJobDispatcher jobDispatcher, IMcpUserPrincipalFactory principals)
{
    // The user of the call and the store as the user sees it.
    protected virtual async Task<(ClaimsPrincipal User, CatalogStoreView View)> GetViewAsync(RequestContext<CallToolRequestParams> context, string storeId)
    {
        var user = context.User;

        return (user, await access.GetStoreViewAsync(user, storeId));
    }

    // The requester of a change another user approved, with the store as the requester sees it, so the call does only what
    // both may do; null otherwise. The requester's view takes the store's catalogs the user's view worked out.
    protected virtual async Task<(string RequesterId, ClaimsPrincipal Requester, CatalogStoreView View)> GetRequesterAsync(
        RequestContext<CallToolRequestParams> context, CatalogStoreView view)
    {
        var requesterId = context.GetPendingChangeRequesterId();
        var requester = await principals.CreateRequesterAsync(requesterId, context.User.GetUserId());
        var requesterView = requester == null ? null : await access.GetStoreViewAsync(requester, view.Store.Id, view.StoreCatalogs);

        return (requesterId, requester, requesterView);
    }

    // expected_count against the list of the call, and the most a call takes. items: what the list holds, such as "rows";
    // holds and given: how the call gives them, such as "holds" and "sent".
    protected virtual void CheckCount(int? expectedCount, int count, int maxCount, string items, string holds, string given)
    {
        if (expectedCount == null)
        {
            throw new McpException($"expected_count is required: the number of {items} the call {holds}, so {items} lost on the way are found.");
        }

        if (expectedCount != count)
        {
            throw new McpException(string.Create(CultureInfo.InvariantCulture,
                $"expected {expectedCount:N0} {items}, received {count:N0}: {items} were lost on the way. Send the call again."));
        }

        if (count > maxCount)
        {
            throw new McpException(string.Create(CultureInfo.InvariantCulture,
                $"{count:N0} {items} were {given}; a call takes at most {maxCount:N0}. Send them in several calls."));
        }
    }

    // A call that changes nothing is refused, with the refused rows and their reasons.
    protected virtual void EnsureChanges(IList<ProductSetupRow> rows)
    {
        if (!rows.Any(x => !x.IsRefused && x.HasChanges))
        {
            throw new McpException(GetNothingToChangeMessage(rows));
        }
    }

    protected abstract string GetNothingToChangeMessage(IList<ProductSetupRow> rows);

    // The payload of an approved run's job: the approved change, the store, the user it runs as and the requester.
    protected virtual TPayload CreatePayload<TPayload>(RequestContext<CallToolRequestParams> context, CatalogStoreView view, string requesterId)
        where TPayload : ProductJobPayload
    {
        var payload = AbstractTypeFactory<TPayload>.TryCreateInstance();
        payload.PendingChangeId = context.GetExecutedPendingChangeId();
        payload.StoreId = view.Store.Id;
        payload.UserId = context.User.GetUserId();
        payload.RequesterId = requesterId;

        return payload;
    }

    // Queues the approved run's job, which get_job_status follows; the run answers with the job's handle alone.
    protected virtual Task<McpJobHandle> EnqueueAsync<TJob>(RequestContext<CallToolRequestParams> context, ProductJobPayload payload, string title,
        int totalCount)
        where TJob : class
    {
        var request = AbstractTypeFactory<McpJobRequest>.TryCreateInstance();
        request.Title = title;
        request.TotalCount = totalCount;

        return jobDispatcher.EnqueueAsync<TJob>(context, payload, request);
    }
}
