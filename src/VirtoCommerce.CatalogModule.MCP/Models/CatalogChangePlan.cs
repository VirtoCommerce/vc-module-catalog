using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The plan of one call, made on the data of the moment without saving anything: the changes in the order they are
// applied, or the errors that refuse the call.
public class CatalogChangePlan
{
    public CatalogDraft Draft { get; set; }

    public IList<CatalogPlannedChange> Changes { get; set; } = [];

    public IList<string> Errors { get; set; } = [];

    // setup_catalog: the categories and properties of the request that exist already and are left as they are.
    public int UnchangedCategories { get; set; }

    public int UnchangedProperties { get; set; }

    // About the call as a whole, such as an existing property whose definition differs from the request.
    public IList<string> Warnings { get; set; } = [];
}
