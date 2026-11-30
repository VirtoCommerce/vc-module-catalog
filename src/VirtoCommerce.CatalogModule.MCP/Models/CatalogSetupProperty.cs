using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// A property as setup_catalog and add_property take it, in the names get_catalog_structure shows: type short_text when
// left out, applies_to product when left out; values make it a dictionary property with those values.
public class CatalogSetupProperty
{
    public string Name { get; set; }

    public string DisplayName { get; set; }

    public string Type { get; set; }

    public bool? Required { get; set; }

    public bool? Multivalue { get; set; }

    public IList<string> Values { get; set; }

    public string AppliesTo { get; set; }
}
