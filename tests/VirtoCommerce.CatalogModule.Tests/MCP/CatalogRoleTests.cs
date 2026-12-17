using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Extensions;
using VirtoCommerce.CatalogModule.Core.MCP;
using VirtoCommerce.CatalogModule.MCP.Roles;
using VirtoCommerce.MCP.Testing;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// The catalog manager's role, assembled from Catalog's declaration and the parts of a product's setup.
[Trait("Category", "Unit")]
public class CatalogRoleTests
{
    // The README heading whose json block lists the permissions Catalog declares.
    private const string ReadmeRoleHeading = "### The role";

    [Fact]
    public async Task TheRole_HoldsCatalogsDeclaration_AndThePermissionsOfEveryPartOfAProduct()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData(), x => x.AddProductSetupPart<TestPricePart>());

        // Act
        var permissions = harness.GetRolePermissions(CatalogManagerRole.Id);

        // Assert: Catalog's own part, product, and the stand-in of Pricing's part, price
        Assert.Equal([.. DeclaredPermissions(), "catalog:products:read", "catalog:products:update", "pricing:read", "pricing:update"], permissions);
    }

    // A module that is not installed registers no part, so its permissions are not in the role.
    [Fact]
    public async Task TheRole_LacksThePermissionsOfAPart_WhoseModuleIsNotInstalled()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var permissions = harness.GetRolePermissions(CatalogManagerRole.Id);

        // Assert
        Assert.Equal([.. DeclaredPermissions(), "catalog:products:read", "catalog:products:update"], permissions);
    }

    // The README writes down exactly what Catalog declares, so it cannot fall behind the code.
    [Fact]
    public void TheReadme_ListsThePermissionsCatalogDeclares()
    {
        // Act & Assert
        McpReadme.Find().VerifyPermissions(ReadmeRoleHeading, DeclaredPermissions());
    }

    // Role names are unique on a platform, and a plain job title such as Catalog manager is often an installation's own
    // role: Agent setup creates the role under a name that says it is for AI agents.
    [Fact]
    public void TheRole_IsNamedForAIAgents()
    {
        // Act & Assert
        Assert.Equal("Catalog manager (AI agents)", CatalogManagerRoleDeclaration.Create().Name);
    }

    private static List<string> DeclaredPermissions()
    {
        return CatalogManagerRoleDeclaration.Create().Permissions.Select(x => x.Name).ToList();
    }
}
