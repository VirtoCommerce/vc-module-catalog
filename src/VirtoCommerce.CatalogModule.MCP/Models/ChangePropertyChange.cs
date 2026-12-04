using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// change_property: the property by its name, of the category or found in the catalog; a field left out changes nothing.
public class ChangePropertyChange
{
    public string Category { get; set; }

    public string Property { get; set; }

    public string DisplayName { get; set; }

    public bool? Required { get; set; }

    public IList<string> AddValues { get; set; }

    public IList<string> RemoveValues { get; set; }
}
