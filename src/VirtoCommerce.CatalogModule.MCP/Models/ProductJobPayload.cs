namespace VirtoCommerce.CatalogModule.MCP.Models;

// Holds the change's id, not its arguments, which the change keeps once.
public class ProductJobPayload
{
    public string PendingChangeId { get; set; }

    public string StoreId { get; set; }

    public string UserId { get; set; }

    // The user who requested the approved change; null for a call without a change.
    public string RequesterId { get; set; }
}
