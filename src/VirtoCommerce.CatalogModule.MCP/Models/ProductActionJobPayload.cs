using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What the job of delete_products, take_products_off_sale or put_products_on_sale needs: the approved change, whose
// arguments name the products, so they are kept once; the store; the user it runs as, the approver, and the change's
// requester, so the job does only what both may do; the action and the way off sale (ProductActions). The products only
// when the tool ran without a change, as a test calls it.
public class ProductActionJobPayload
{
    public string PendingChangeId { get; set; }

    public string StoreId { get; set; }

    public string UserId { get; set; }

    // The user who requested the approved change; null for a call without a change.
    public string RequesterId { get; set; }

    public string Action { get; set; }

    public string Mode { get; set; }

    public IList<string> Skus { get; set; }
}
