using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What the job of delete_products, take_products_off_sale or put_products_on_sale needs: the approved change, whose
// arguments name the products, so they are kept once; the store; the user it runs as, the approver; the action and the
// way off sale (ProductActions). The products only when the tool ran without a change, as a test calls it.
public class ProductActionJobPayload
{
    public string PendingChangeId { get; set; }

    public string StoreId { get; set; }

    public string UserId { get; set; }

    public string Action { get; set; }

    public string Mode { get; set; }

    public IList<string> Skus { get; set; }
}
