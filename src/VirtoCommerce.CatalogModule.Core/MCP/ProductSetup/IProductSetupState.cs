using System.Collections.Generic;
using System.Threading.Tasks;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// In the shape of the part's section, so a state sent back changes nothing; only what the store's customers get, such
// as the store's price lists or centers, never every store's data.
public interface IProductSetupState : IProductSetupPart
{
    // By product id; a product the part has nothing for may be left out.
    Task<IDictionary<string, object>> GetStatesAsync(ProductSetupContext context);
}
