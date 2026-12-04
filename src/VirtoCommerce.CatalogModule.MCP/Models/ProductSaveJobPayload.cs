using System.Collections.Generic;
using System.Text.Json;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What the job of save_products needs: the approved change, whose arguments hold the rows, so the rows are kept once, the
// store and the users (ProductJobPayload). Rows only when the tool ran without a change, as a test calls it.
public class ProductSaveJobPayload : ProductJobPayload
{
    public IList<JsonElement> Products { get; set; }
}
