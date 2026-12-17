using VirtoCommerce.CatalogModule.Core;
using VirtoCommerce.CatalogModule.Core.MCP;
using VirtoCommerce.MCP.Core.Roles;
using VirtoCommerce.Platform.Core;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;
using StorePermissions = VirtoCommerce.StoreModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Roles;

// The role of a catalog manager who works through an AI agent, for the MCP module's Agent setup. Catalog declares its own
// permissions here. The modules that plug a part into a product's setup add the part's permissions through the setup
// (ProductSetupRoleSource), and Inventory and Pricing add what their parts do not name, by CatalogManagerRole.Id.
public static class CatalogManagerRoleDeclaration
{
    public static McpRole Create()
    {
        return new McpRole
        {
            Id = CatalogManagerRole.Id,
            ModuleId = ModuleConstants.ModuleId,
            Name = "Catalog manager (AI agents)",
            Description = "Builds and keeps catalogs through an AI agent: sets a catalog up, changes categories and properties, adds and changes products " +
                "with their prices and stock, links them in virtual catalogs, and puts them on sale or takes them off.",
            Permissions =
            [
                Permission(CatalogPermissions.Access, "The Catalog screens that the agent's answers link to."),
                Permission(CatalogPermissions.Read, "The read tools, with store:read."),
                Permission(CatalogPermissions.Create, "create_virtual_catalog."),
                Permission(CatalogPermissions.Update, "The tools that change catalogs and products."),
                Permission(CatalogPermissions.Delete, "delete_products."),
                Permission(CatalogPermissions.CategoriesCreate, "setup_catalog, and a new category."),
                Permission(CatalogPermissions.CategoriesLink, "A category's link in a virtual catalog."),
                Permission(CatalogPermissions.ProductsCreate, "A new product."),
                Permission(CatalogPermissions.ProductsLink, "A product's link in a virtual catalog."),
                Permission(CatalogPermissions.CatalogMetadataPropertyEdit, "A property's settings."),
                Permission(CatalogPermissions.CatalogDictionaryPropertyEdit, "A property's dictionary values."),
                Permission(StorePermissions.Read, "The overview and every product tool, reads and changes alike: the store whose catalog the agent works in."),
                Permission(PlatformConstants.Security.Permissions.AssetCreate, "upload_product_image."),
                Permission(VirtoCommerce.MCP.Core.ModuleConstants.Security.Permissions.AuditRead, "The Agent audit log: what the agent did, and why it was refused."),
            ],
        };
    }

    private static McpRolePermission Permission(string name, string reason)
    {
        return new McpRolePermission { Name = name, Reason = reason };
    }
}
