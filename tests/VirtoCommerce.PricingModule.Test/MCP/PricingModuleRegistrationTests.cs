using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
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
}
