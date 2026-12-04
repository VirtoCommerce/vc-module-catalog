using System.Collections.Generic;
using System.ComponentModel;

namespace VirtoCommerce.CatalogModule.Core.MCP.StoreSetup;

// Catalog's filtering section of a store's setup, as an agent fills it:
// "filtering": { "filters": [ { "property": "Brand" } ] }. The descriptions become the JSON schema that
// get_store_setup_options shows.
public class CatalogStoreSetupFiltersSection
{
    [Description("The storefront's filters, the sidebar of its category and search pages: the complete list, in the " +
        "order the storefront shows them; each property and each currency once. Left out, the filters stay as they are; " +
        "[] removes them all. A filter's property is one of the store's catalog, or of the catalog that the catalog section " +
        "of the same call gives the store. Settings the back office sets and a filter here does not carry, such as how a " +
        "filter sorts its values, stay with the filter's property.")]
    public IList<CatalogStoreSetupFilter> Filters { get; set; }
}
