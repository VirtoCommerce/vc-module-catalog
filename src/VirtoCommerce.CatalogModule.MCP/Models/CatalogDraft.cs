using System;
using System.Collections.Generic;
using System.Security.Claims;
using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// The working copy of one call's catalog: the categories it reads, with the changes it plans applied, so each change sees
// the ones before it. Every category in it is a copy; nothing in it is saved until the changes are applied.
public class CatalogDraft
{
    // The user of the call: the requester in a dry run, the approver in the approved run.
    public ClaimsPrincipal User { get; set; }

    // A copy of the catalog.
    public Catalog Catalog { get; set; }

    // The catalog's root: its top-level categories, and the catalog's own properties.
    public CatalogDraftCategory Root { get; set; }

    // Every category the call has read or added, by its key.
    public IDictionary<string, CatalogDraftCategory> Categories { get; set; } = new Dictionary<string, CatalogDraftCategory>(StringComparer.OrdinalIgnoreCase);

    // The approved run: its answer is kept for the requester, who may read less than the approver, so it names only the
    // catalog's own objects and counts nothing of other catalogs.
    public bool IsApprovedRun { get; set; }

    // The last key given to a category the call adds.
    public int LastNewKey { get; set; }

    // create_virtual_catalog: the catalog is new, so the call reads none of its categories or links.
    public bool IsNewCatalog { get; set; }

    // The links the call adds (true) and removes (false) so far, by CatalogLinkPlanner.GetLinkKey, so a change sees the
    // ones before it.
    public IDictionary<string, bool> PlannedLinks { get; set; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
}
