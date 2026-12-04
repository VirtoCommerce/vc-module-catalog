using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// Every change applied, or the ones applied before the change that failed: nothing is rolled back.
public class CatalogChangeApplyResult
{
    public IList<CatalogPlannedChange> Applied { get; set; } = [];

    public CatalogPlannedChange Failed { get; set; }

    public string Error { get; set; }

    public IList<CatalogPlannedChange> NotApplied { get; set; } = [];
}
