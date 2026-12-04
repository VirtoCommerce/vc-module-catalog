using System;
using System.Collections.Generic;
using System.Security.Claims;
using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// Copies, with the changes planned so far applied, so each change sees the ones before it; nothing in it is saved.
public class CatalogDraft
{
    // The user of the call: the requester in a dry run, the approver in the approved run.
    public ClaimsPrincipal User { get; set; }

    public Catalog Catalog { get; set; }

    public CatalogDraftCategory Root { get; set; }

    public IDictionary<string, CatalogDraftCategory> Categories { get; set; } = new Dictionary<string, CatalogDraftCategory>(StringComparer.OrdinalIgnoreCase);

    // Its answer is kept for the requester, who may read less: it names only the catalog's own objects.
    public bool IsApprovedRun { get; set; }

    public int LastNewKey { get; set; }

    // create_virtual_catalog: the catalog is new, so the call reads none of its categories or links.
    public bool IsNewCatalog { get; set; }

    // By CatalogLinkPlanner.GetLinkKey: true for a link the call adds, false for one it removes.
    public IDictionary<string, bool> PlannedLinks { get; set; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
}
