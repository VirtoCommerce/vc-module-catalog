using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// What keeps each product from being bought in the store. A finding holds sentences only, never a secret, an exception
// message or a trace; its fix names no tool, as the tools add it. Critical means the product cannot be bought.
public interface IProductSetupCheck : IProductSetupPart
{
    Task<IList<McpFinding>> CheckAsync(ProductSetupContext context);
}
