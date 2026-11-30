using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// What applying a plan did: every change applied, or the ones applied before the change that failed. Nothing is rolled
// back.
public class CatalogChangeApplyResult
{
    public IList<CatalogPlannedChange> Applied { get; set; } = [];

    public CatalogPlannedChange Failed { get; set; }

    public string Error { get; set; }

    public IList<CatalogPlannedChange> NotApplied { get; set; } = [];
}
