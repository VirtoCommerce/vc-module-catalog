namespace VirtoCommerce.CatalogModule.Tests.MCP;

// A value set on a product: in the database by the property's name (and a dictionary value's id), in the search index
// under the name in lower case.
public class TestPropertyValue
{
    public string ItemId { get; set; }

    public string Name { get; set; }

    public object Value { get; set; }

    public string DictionaryItemId { get; set; }
}
