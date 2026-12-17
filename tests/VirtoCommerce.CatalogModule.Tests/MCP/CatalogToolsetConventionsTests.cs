using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP;
using VirtoCommerce.CatalogModule.MCP;
using VirtoCommerce.MCP.Testing;
using Xunit;
using static VirtoCommerce.CatalogModule.Tests.MCP.CatalogToolsTestContext;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

[Trait("Category", "Unit")]
public class CatalogToolsetConventionsTests
{
    public static readonly string[] ReadTools =
    [
        "find_products_not_for_sale", "get_catalog_overview", "get_catalog_structure", "get_product", "get_virtual_catalog", "search_products",
    ];

    // upload_product_image, decided (design R4.6, QC): it keeps one file and changes no product, so it has no approval and
    // nothing to preview; a file of the same name is replaced. The products change only through save_products, approved.
    [Fact]
    public void Toolset_FollowsTheMcpConventions()
    {
        McpToolsetConventions.Verify<McpAssemblyMarker>(x => x
            .Ignore(McpConventionRules.DryRun, "upload_product_image", "It keeps one file and changes no product: no approval reads a preview.")
            .Ignore(McpConventionRules.Safeguard, "upload_product_image", "Uploads need no approval ('I don't want 300 approvals'); a file of the " +
                "same name is replaced, and products change only through save_products, which is approved."));
    }

    // The catalog manager's role as the platform assembles it, here from Catalog's declaration and Catalog's own part.
    [Fact]
    public async Task AUserWithTheRolePermissions_SeesEveryCatalogTool()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var visible = harness.GetVisibleToolNames(McpTestUser.WithPermissions("catalog-manager", harness.GetRolePermissions(CatalogManagerRole.Id)));

        // Assert
        Assert.Equal(
        [
            "apply_catalog_changes", "apply_virtual_catalog_changes", "create_virtual_catalog", "delete_products",
            "find_products_not_for_sale", "get_catalog_overview", "get_catalog_structure", "get_product", "get_virtual_catalog",
            "put_products_on_sale", "save_products", "search_products", "setup_catalog", "take_products_off_sale",
            "upload_product_image",
        ], visible);
    }

    [Fact]
    public async Task AManagerOfOneCatalog_SeesTheReadTools()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var visible = harness.GetVisibleToolNames(ManagerOf(CatalogToolsTestData.CatalogX));

        // Assert
        Assert.Equal(ReadTools, visible);
    }

    [Fact]
    public async Task AUserWithoutStoreRead_SeesOnlyTheCatalogTools()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var visible = harness.GetVisibleToolNames(McpTestUser.WithPermissions("catalog-reader", "catalog:read"));

        // Assert
        Assert.Equal(["get_catalog_structure", "get_virtual_catalog"], visible);
    }

    [Fact]
    public async Task AUserWithoutCatalogPermissions_SeesNoTool()
    {
        // Arrange
        await using var harness = CreateHarness(new CatalogToolsTestData());

        // Act
        var visible = harness.GetVisibleToolNames(McpTestUser.WithPermissions("store-reader", "store:read"));

        // Assert
        Assert.Empty(visible);
    }
}
