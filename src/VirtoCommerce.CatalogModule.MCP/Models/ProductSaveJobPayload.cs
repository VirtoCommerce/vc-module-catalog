using System.Collections.Generic;
using System.Text.Json;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// Products only when the tool ran without a change, as a test calls it: an approved change keeps the rows.
public class ProductSaveJobPayload : ProductJobPayload
{
    public IList<JsonElement> Products { get; set; }
}
