using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// How every part writes a product's findings: a solution changes it for all parts by registering its own.
public interface IProductSetupFindings
{
    McpFinding ForProduct(CatalogProduct product, string part, string id, string severity);
}
