using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// An own category of a new virtual catalog, as create_virtual_catalog takes it: its name, what is linked into it, and the
// categories under it.
public class VirtualCatalogCategory
{
    public string Name { get; set; }

    public IList<CatalogLinkRequest> Links { get; set; }

    public IList<VirtualCatalogCategory> Children { get; set; }
}
