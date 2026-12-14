using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Extensions;
using VirtoCommerce.CatalogModule.Core.MCP;
using VirtoCommerce.CatalogModule.MCP.Roles;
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
        // Arrange
        var declared = DeclaredPermissions();

        // Act
        var written = ReadReadmeJsonBlock(ReadmeRoleHeading);

        // Assert
        var notDeclared = written.Except(declared, StringComparer.OrdinalIgnoreCase).ToList();
        var notWritten = declared.Except(written, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.True(notDeclared.Count == 0 && notWritten.Count == 0,
            $"README.md, '{ReadmeRoleHeading}': lists [{string.Join(", ", notDeclared)}] that Catalog does not declare, and lacks [{string.Join(", ", notWritten)}] that it declares.");
    }

    private static List<string> DeclaredPermissions()
    {
        return CatalogManagerRoleDeclaration.Create().Permissions.Select(x => x.Name).ToList();
    }

    // The json block that follows the heading in the repository's README.md.
    private static List<string> ReadReadmeJsonBlock(string heading)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "VirtoCommerce.CatalogModule.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var lines = File.ReadAllLines(Path.Combine(directory.FullName, "README.md"));
        var start = Array.FindIndex(lines, x => x.Trim() == heading);
        Assert.True(start >= 0, $"README.md has no '{heading}'.");
        var open = Array.FindIndex(lines, start + 1, x => x.Trim() == "```json");
        var close = open < 0 ? -1 : Array.FindIndex(lines, open + 1, x => x.Trim() == "```");
        Assert.True(open > start && close > open, $"README.md has no json block after '{heading}'.");

        return JsonSerializer.Deserialize<List<string>>(string.Join(Environment.NewLine, lines[(open + 1)..close]));
    }
}
