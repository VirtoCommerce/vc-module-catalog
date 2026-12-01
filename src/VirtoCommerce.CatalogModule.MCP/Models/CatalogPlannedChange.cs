using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// One planned change of a catalog: what the preview shows, the permissions it needs, and what the applier saves.
public class CatalogPlannedChange
{
    // The change's place in apply_catalog_changes, from 1; 0 for setup_catalog.
    public int Number { get; set; }

    // One of CatalogChangeOperations.
    public string Operation { get; set; }

    // The category it adds, renames, moves or removes; for a property, the category that owns it, or the root; for a link,
    // the own category of the virtual catalog it goes into or out of, or the root.
    public CatalogDraftCategory Category { get; set; }

    // create_catalog: the new catalog; add_link and remove_link: the virtual catalog of the link.
    public Catalog Catalog { get; set; }

    // add_link and remove_link: the linked category or product, as saved.
    public Category LinkedCategory { get; set; }

    public CatalogProduct LinkedProduct { get; set; }

    // move_category: the parent before and after.
    public CatalogDraftCategory FromParent { get; set; }

    public CatalogDraftCategory ToParent { get; set; }

    // rename_category: the new name.
    public string Name { get; set; }

    // A copy of the property as planned; as saved, for a removal.
    public Property Property { get; set; }

    // change_property: the property's own fields change (display name, required), so the property is saved.
    public bool PropertyChanged { get; set; }

    // Dictionary values the change adds or removes.
    public IList<PropertyDictionaryItem> AddedValues { get; set; } = [];

    public IList<PropertyDictionaryItem> RemovedValues { get; set; } = [];

    // remove_category: what the removal deletes.
    public CategoryRemovalLoss Loss { get; set; }

    public IList<CatalogPermissionNeed> Permissions { get; set; } = [];

    // The rows of the preview.
    public IList<McpFieldChange> Changes { get; set; } = [];

    public IList<string> Warnings { get; set; } = [];

    // How answers name the change: "change 3 (remove_category 'Printers > Old')", or "category 'Printers > Laser'".
    public string Label { get; set; }
}
