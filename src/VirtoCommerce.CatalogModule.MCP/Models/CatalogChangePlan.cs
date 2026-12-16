using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class CatalogChangePlan
{
    public CatalogDraft Draft { get; set; }

    public IList<CatalogPlannedChange> Changes { get; set; } = [];

    public IList<string> Errors { get; set; } = [];

    // setup_catalog: the request's categories and properties that exist already.
    public int UnchangedCategories { get; set; }

    public int UnchangedProperties { get; set; }

    public IList<string> Warnings { get; set; } = [];
}
