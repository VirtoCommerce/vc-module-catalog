using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// change_property: the property named by its name, of the category (a path or an id) or, without one, found in the
// catalog by its name. A field left out changes nothing; dictionary values are named additions and removals.
public class ChangePropertyChange
{
    public string Category { get; set; }

    public string Property { get; set; }

    public string DisplayName { get; set; }

    public bool? Required { get; set; }

    public IList<string> AddValues { get; set; }

    public IList<string> RemoveValues { get; set; }
}
