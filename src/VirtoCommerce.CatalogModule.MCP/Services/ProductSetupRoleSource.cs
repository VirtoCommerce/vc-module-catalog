using System;
using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.CatalogModule.Core.MCP;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.MCP.Core.Roles;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The permissions of every part of a product's setup, added to the catalog manager's role: a module that plugs a part in
// gives the role the part's permissions as it adds the part, and Catalog references none of them. A part names no module,
// so each permission belongs to the module that registered it.
public class ProductSetupRoleSource(IProductSetupService setupService) : IMcpRoleSource
{
    public virtual IEnumerable<McpRoleAddition> GetAdditions()
    {
        return setupService.GetParts().Select(part => new McpRoleAddition
        {
            RoleId = CatalogManagerRole.Id,
            Permissions = GetPermissionNames(part.Permissions)
                .Select(name => new McpRolePermission { Name = name, Reason = $"{part.Title}: a part of a product's setup." })
                .ToList(),
        });
    }

    // Reading the part, changing it, and setting it up on a new product.
    protected virtual IEnumerable<string> GetPermissionNames(McpSetupPermissions permissions)
    {
        return new[] { permissions?.Read, permissions?.Update, permissions?.Create }
            .Where(x => !string.IsNullOrEmpty(x))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
