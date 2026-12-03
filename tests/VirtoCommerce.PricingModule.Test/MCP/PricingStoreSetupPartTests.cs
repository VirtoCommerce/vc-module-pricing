using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.PricingModule.Data.MCP.StoreSetup;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using Xunit;
using static VirtoCommerce.PricingModule.Test.MCP.PricingSetupTestContext;
using static VirtoCommerce.PricingModule.Test.MCP.PricingSetupTestData;

namespace VirtoCommerce.PricingModule.Test.MCP;

// Pricing's "pricing" part of a store's setup: in each store currency, a price list without conditions that reaches the
// store, and prices in it. The store X sells in USD (its default) and EUR.
[Trait("Category", "Unit")]
public class PricingStoreSetupPartTests
{
    [Fact]
    public async Task CheckAsync_InEachCurrency_FindsNoPriceList_OrAnEmptyOne()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("usd", "USD", "Base USD");
        data.Assign("usd", catalogId: CatalogX);
        var part = CreateStorePart(data);
        var context = new StoreSetupContext { Store = data.GetStore(StoreX) };

        // Act
        var empty = await part.CheckAsync(context);
        var euroOnly = await part.CheckAsync(new StoreSetupContext { Store = data.GetStore(StoreX), Currency = "eur" });
        data.AddPrice("usd", "p1", 10);
        var priced = await part.CheckAsync(context);

        // Assert
        Assert.Equal(["pricing-price-list-empty critical", "pricing-no-price-list warning"], empty.Select(x => $"{x.Id} {x.Severity}"));
        Assert.Equal("The price list 'Base USD', which every customer of the store gets in USD, holds no price.", empty[0].Evidence);
        Assert.Equal("No price list reaches the store in EUR", empty[1].Title);
        Assert.All(empty, x => Assert.Equal((PricingStoreSetupPart.PartName, (string)null), (x.Category, x.Screen)));
        Assert.Equal(["pricing-no-price-list"], priced.Select(x => x.Id));
        Assert.Equal(["pricing-no-price-list"], euroOnly.Select(x => x.Id));
    }

    // A price list with conditions does not count, as only some customers get its prices; nor does one of a priority below
    // 0, which the storefront never picks.
    [Fact]
    public async Task CheckAsync_APriceListWithConditions_OrANegativePriority_DoesNotCount()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("vip", "USD", "VIP USD");
        data.Assign("vip", storeId: StoreZ, conditional: true);
        data.AddPrice("vip", "p1", 10);
        data.AddPricelist("never", "USD", "Never USD");
        data.Assign("never", storeId: StoreZ, priority: -1);
        data.AddPrice("never", "p1", 10);

        // Act
        var findings = await CreateStorePart(data).CheckAsync(new StoreSetupContext { Store = data.GetStore(StoreZ) });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal(("pricing-no-price-list", McpFindingSeverities.Critical), (finding.Id, finding.Severity));
    }

    // The storefront takes a product's price from the first price list that has one (DefaultPricingPriorityFilterPolicy), so
    // an empty price list without conditions above one with prices leaves the customers their prices.
    [Fact]
    public async Task CheckAsync_AnEmptyPriceList_AboveOneWithPrices_FindsNothing()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("special", "USD", "Special USD");
        data.Assign("special", catalogId: CatalogX, priority: 10);
        data.AddPricelist("base", "USD", "Base USD");
        data.Assign("base", catalogId: CatalogX, priority: 1);
        data.AddPrice("base", "p1", 10);

        // Act
        var findings = await CreateStorePart(data).CheckAsync(new StoreSetupContext { Store = data.GetStore(StoreX), Currency = "USD" });

        // Assert
        Assert.Empty(findings.Select(x => $"{x.Id} {x.Severity}"));
    }

    // With every price list without conditions empty, the finding names the first, which the products' prices go to; the
    // prices of a list with conditions or of a priority below 0 do not count.
    [Fact]
    public async Task CheckAsync_EveryPriceListWithoutConditionsEmpty_NamesTheFirst()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("special", "USD", "Special USD");
        data.Assign("special", catalogId: CatalogX, priority: 10);
        data.AddPricelist("base", "USD", "Base USD");
        data.Assign("base", catalogId: CatalogX, priority: 1);
        data.AddPricelist("vip", "USD", "VIP USD");
        data.Assign("vip", storeId: StoreX, priority: 20, conditional: true);
        data.AddPrice("vip", "p1", 8);
        data.AddPricelist("never", "USD", "Never USD");
        data.Assign("never", storeId: StoreX, priority: -1);
        data.AddPrice("never", "p1", 9);

        // Act
        var findings = await CreateStorePart(data).CheckAsync(new StoreSetupContext { Store = data.GetStore(StoreX), Currency = "USD" });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal(("pricing-price-list-empty", McpFindingSeverities.Critical), (finding.Id, finding.Severity));
        Assert.Equal("The price list 'Special USD', which every customer of the store gets in USD, holds no price.", finding.Evidence);
    }
}
