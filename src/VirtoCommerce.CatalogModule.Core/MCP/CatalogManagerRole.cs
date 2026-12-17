namespace VirtoCommerce.CatalogModule.Core.MCP;

// The catalog manager's role, which Catalog declares for the MCP module's Agent setup in its MCP code
// (CatalogManagerRoleDeclaration). Inventory and Pricing add their permissions to the role by this id.
public static class CatalogManagerRole
{
    public const string Id = "catalog-manager";
}
