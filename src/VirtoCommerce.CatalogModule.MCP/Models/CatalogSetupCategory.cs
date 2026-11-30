using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// A category of setup_catalog's tree, matched by name under its parent: { name, properties?, children? }.
public class CatalogSetupCategory
{
    public string Name { get; set; }

    public IList<CatalogSetupProperty> Properties { get; set; }

    public IList<CatalogSetupCategory> Children { get; set; }
}
