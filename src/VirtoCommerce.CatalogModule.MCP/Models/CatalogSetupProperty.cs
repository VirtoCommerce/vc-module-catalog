using System.Collections.Generic;

namespace VirtoCommerce.CatalogModule.MCP.Models;

// Defaults: type short_text, applies_to product; values make it a dictionary property.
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
