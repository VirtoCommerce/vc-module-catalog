using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.MCP.Services;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class CatalogDraftCategory
{
    // The category's id; a category the call adds has a key of its own until it is saved. Empty for the root.
    public string Key { get; set; }

    // A copy, with the planned name and parent.
    public Category Category { get; set; }

    // Null for the root.
    public CatalogDraftCategory Parent { get; set; }

    public bool IsRoot => Category == null;

    public bool IsNew { get; set; }

    // Linked into the catalog from another catalog: it shows in paths and is never changed here.
    public bool IsLinked { get; set; }

    public bool IsRemoved { get; set; }

    // Read when the call needs them: null until then.
    public IList<CatalogDraftCategory> Children { get; set; }

    // Its own (copies), read when the call needs them: null until then; the root's are the catalog's own.
    public IList<Property> Properties { get; set; }

    // As get_catalog_structure shows paths; empty for the root.
    public string Path
    {
        get
        {
            if (IsRoot)
            {
                return string.Empty;
            }

            return Parent == null || Parent.IsRoot ? Category.Name : $"{Parent.Path}{CatalogTree.PathSeparator}{Category.Name}";
        }
    }
}
