using System.Collections.Generic;
using System.Text.Json;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What the job of save_products needs: the approved change, whose arguments hold the rows, so the rows are kept once; the
// store; and the user it runs as, the approver. Rows only when the tool ran without a change, as a test calls it.
public class ProductSaveJobPayload
{
    public string PendingChangeId { get; set; }

    public string StoreId { get; set; }

    public string UserId { get; set; }

    public IList<JsonElement> Products { get; set; }
}
