using System.ComponentModel;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// The section of TestPricePart in a product row, with the shape a part gives its section.
[Description("The product's list price: { \"list\": 99.50 }.")]
public class TestPriceSection
{
    public decimal? List { get; set; }
}
