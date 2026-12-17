using System.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.CatalogModule.Core.MCP;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.MCP.Core.Roles;
using VirtoCommerce.MCP.Testing;
using VirtoCommerce.Platform.Core.Modularity;
using VirtoCommerce.PricingModule.Data.MCP;
using VirtoCommerce.PricingModule.Data.MCP.ProductSetup;
using VirtoCommerce.PricingModule.Data.MCP.StoreSetup;
using VirtoCommerce.PricingModule.Web;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using Xunit;

namespace VirtoCommerce.PricingModule.Test.MCP;

[Trait("Category", "Unit")]
public class PricingModuleRegistrationTests
{
    // The store's price lists, the price part of a product as a store sells it and the pricing part of a store's setup are
    // registered with the MCP module installed or not, as Catalog's product setup and Store's setup run without it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Initialize_RegistersThePricingParts_WithOrWithoutTheMcpModule(bool mcpInstalled)
    {
        // Arrange
        var moduleService = new Mock<IModuleService>();
        moduleService.Setup(x => x.IsInstalled("VirtoCommerce.MCP")).Returns(mcpInstalled);
        var module = new Module { Configuration = new ConfigurationBuilder().Build(), ModuleService = moduleService.Object };
        var services = new ServiceCollection();

        // Act
        module.Initialize(services);

        // Assert
        Assert.Contains(services, x => x.ServiceType == typeof(StorePricelists) && x.ImplementationType == typeof(StorePricelists));
        Assert.Contains(services, x => x.ServiceType == typeof(IProductSetupPart) && x.ImplementationType == typeof(PriceProductSetupPart));
        Assert.Contains(services, x => x.ServiceType == typeof(IStoreSetupPart) && x.ImplementationType == typeof(PricingStoreSetupPart));
    }

    // Pricing's permissions in the catalog manager's role go with the MCP module: none without it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Initialize_AddsPricingsPermissionsToTheCatalogManagerRole_OnlyWithTheMcpModule(bool mcpInstalled)
    {
        // Arrange
        var moduleService = new Mock<IModuleService>();
        moduleService.Setup(x => x.IsInstalled("VirtoCommerce.MCP")).Returns(mcpInstalled);
        var module = new Module { Configuration = new ConfigurationBuilder().Build(), ModuleService = moduleService.Object };
        var services = new ServiceCollection();

        // Act
        module.Initialize(services);

        // Assert
        var additions = services.Where(x => x.ServiceType == typeof(McpRoleAddition)).Select(x => (McpRoleAddition)x.ImplementationInstance).ToList();
        Assert.Equal(mcpInstalled ? 1 : 0, additions.Count);
        if (mcpInstalled)
        {
            var addition = additions.Single();
            Assert.Equal((CatalogManagerRole.Id, "VirtoCommerce.Pricing"), (addition.RoleId, addition.ModuleId));
            Assert.Equal(["pricing:access", "pricing:create"], addition.Permissions.Select(x => x.Name));
        }
    }

    // The README writes down exactly what Pricing adds, so it cannot fall behind the code.
    [Fact]
    public void TheReadme_ListsThePermissionsPricingAdds()
    {
        // Arrange
        var added = PricingRolePermissions.ForCatalogManager().Select(x => x.Name);

        // Act & Assert
        McpReadme.Find().VerifyPermissions("### The catalog manager's role", added);
    }
}
