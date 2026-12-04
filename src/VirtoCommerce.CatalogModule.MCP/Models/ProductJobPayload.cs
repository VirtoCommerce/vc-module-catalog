namespace VirtoCommerce.CatalogModule.MCP.Models;

// What the job of a bulk product tool needs to know of its call: the approved change, whose arguments hold what the call
// names, so it is kept once; the store; the user it runs as, the approver, and the change's requester, so the job does
// only what both may do.
public class ProductJobPayload
{
    public string PendingChangeId { get; set; }

    public string StoreId { get; set; }

    public string UserId { get; set; }

    // The user who requested the approved change; null for a call without a change.
    public string RequesterId { get; set; }
}
