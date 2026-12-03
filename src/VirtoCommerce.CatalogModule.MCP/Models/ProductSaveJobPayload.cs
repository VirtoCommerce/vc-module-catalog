using System.Collections.Generic;
using System.Text.Json;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What the job of save_products needs: the approved change, whose arguments hold the rows, so the rows are kept once; the
// store; the user it runs as, the approver, and the change's requester, so the job saves only what both may save. Rows
// only when the tool ran without a change, as a test calls it.
public class ProductSaveJobPayload
{
    public string PendingChangeId { get; set; }

    public string StoreId { get; set; }

    public string UserId { get; set; }

    // The user who requested the approved change; null for a call without a change.
    public string RequesterId { get; set; }

    public IList<JsonElement> Products { get; set; }
}
