using System;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.CatalogModule.Core.MCP;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.MCP.StoreSetup;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.CatalogModule.Web;
using VirtoCommerce.MCP.Core.Roles;
using VirtoCommerce.Platform.Core.Modularity;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using Xunit;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

[Trait("Category", "Unit")]
public class CatalogModuleRegistrationTests
{
    // The product setup is registered with the MCP module installed or not, as Pricing and Inventory add their parts to it;
    // the tools' services only with it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Initialize_RegistersTheProductSetup_AndTheToolsOnlyWithTheMcpModule(bool mcpInstalled)
    {
        // Arrange
        var moduleService = new Mock<IModuleService>();
        moduleService.Setup(x => x.IsInstalled("VirtoCommerce.MCP")).Returns(mcpInstalled);
        var module = new Module { Configuration = new ConfigurationBuilder().Build(), ModuleService = moduleService.Object };
        var services = new ServiceCollection();

        // Act
        module.Initialize(services);

        // Assert
        Assert.Contains(services, x => x.ServiceType == typeof(IProductSetupService) && x.ImplementationType == typeof(ProductSetupService));
        Assert.Contains(services, x => x.ServiceType == typeof(IProductSetupPart) && x.ImplementationType == typeof(CatalogProductSetupPart));
        Assert.Equal(mcpInstalled, services.Any(x => x.ServiceType == typeof(CatalogAccess)));
    }

    // The role goes with the tools: without the MCP module Catalog declares no role and no source of one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Initialize_DeclaresTheCatalogManagerRole_OnlyWithTheMcpModule(bool mcpInstalled)
    {
        // Arrange
        var moduleService = new Mock<IModuleService>();
        moduleService.Setup(x => x.IsInstalled("VirtoCommerce.MCP")).Returns(mcpInstalled);
        var module = new Module { Configuration = new ConfigurationBuilder().Build(), ModuleService = moduleService.Object };
        var services = new ServiceCollection();

        // Act
        module.Initialize(services);

        // Assert
        string[] expectedRoles = mcpInstalled ? [CatalogManagerRole.Id] : [];
        Type[] expectedSources = mcpInstalled ? [typeof(ProductSetupRoleSource)] : [];
        Assert.Equal(expectedRoles, services.Where(x => x.ServiceType == typeof(McpRole)).Select(x => ((McpRole)x.ImplementationInstance).Id));
        Assert.Equal(expectedSources, services.Where(x => x.ServiceType == typeof(IMcpRoleSource)).Select(x => x.ImplementationType));
    }

    // Catalog's two parts of a store's setup, each behind its own permissions: the catalog, and the storefront's filters.
    [Fact]
    public void Initialize_RegistersTheCatalogPart_AndTheFiltersPart_OfAStoresSetup()
    {
        // Arrange
        var module = new Module { Configuration = new ConfigurationBuilder().Build(), ModuleService = Mock.Of<IModuleService>() };
        var services = new ServiceCollection();

        // Act
        module.Initialize(services);

        // Assert
        var parts = services.Where(x => x.ServiceType == typeof(IStoreSetupPart)).Select(x => x.ImplementationType).ToList();
        Assert.Equal([typeof(CatalogStoreSetupPart), typeof(CatalogStoreSetupFiltersPart)], parts);
    }
}
