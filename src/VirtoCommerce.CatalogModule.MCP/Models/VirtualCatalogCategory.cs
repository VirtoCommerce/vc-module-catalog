using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

public class VirtualCatalogCategory
{
    public string Name { get; set; }

    public IList<CatalogLinkRequest> Links { get; set; }

    public IList<VirtualCatalogCategory> Children { get; set; }
}
