using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Data.MCP.StoreSetup;

public class CatalogStoreSetupFiltersPlan : McpSetupPartPlan
{
    // Null when the filters stay as they are.
    public IList<IBrowseFilter> Filters { get; set; }
}
