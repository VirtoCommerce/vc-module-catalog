using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Data.MCP.StoreSetup;

// The plan of the filtering section: the store's filters as applying saves them.
public class CatalogStoreSetupFiltersPlan : McpSetupPartPlan
{
    // The section's list, converted as the back office converts its rows; null when the filters stay as they are, left
    // out of the section or the list the store has.
    public IList<IBrowseFilter> Filters { get; set; }
}
