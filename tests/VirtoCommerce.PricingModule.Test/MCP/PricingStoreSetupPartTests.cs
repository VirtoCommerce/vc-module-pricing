using System;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.PricingModule.Data.MCP.StoreSetup;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using Xunit;
using static VirtoCommerce.PricingModule.Test.MCP.PricingSetupTestContext;
using static VirtoCommerce.PricingModule.Test.MCP.PricingSetupTestData;

namespace VirtoCommerce.PricingModule.Test.MCP;

// Pricing's "pricing" part of a store's setup: in each store currency, a price list that reaches the store, a price in one
// of them, and a price in one without conditions, which every customer gets. The store X sells in USD (its default) and
// EUR; the store Z sells another catalog in USD.
[Trait("Category", "Unit")]
public class PricingStoreSetupPartTests
{
    // The permission Store gives the store administrator's role for the part: its findings show to readers of the price
    // lists, it changes nothing, and Pricing's permissions cannot be limited to stores.
    [Fact]
    public void Permissions_ShowToReadersOfThePriceLists()
    {
        // Act
        var permissions = CreateStorePart(new PricingSetupTestData()).Permissions;

        // Assert
        Assert.Equal(("pricing:read", (string)null, (string)null, (string)null),
            (permissions.Read, permissions.Update, permissions.Create, permissions.ScopeType));
    }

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
        Assert.Equal("The price list 'Base USD', the only one that reaches the store in USD, holds no price.", empty[0].Evidence);
        Assert.Equal("No price list reaches the store in EUR", empty[1].Title);
        Assert.All(empty, x => Assert.Equal((PricingStoreSetupPart.PartName, (string)null), (x.Category, x.Screen)));
        Assert.Equal(["pricing-no-price-list"], priced.Select(x => x.Id));
        Assert.Equal(["pricing-no-price-list"], euroOnly.Select(x => x.Id));
    }

    // No price list in the default currency is assigned to the store or to its catalog with dates covering today and a
    // priority of 0 or more, with or without conditions: nobody can buy, so it is critical.
    [Fact]
    public async Task CheckAsync_NoPriceListReachesTheStore_IsCritical()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("expired", "USD", "Expired USD");
        data.Assign("expired", storeId: StoreZ, endDate: DateTime.UtcNow.AddDays(-1));
        data.AddPrice("expired", "p1", 10);
        data.AddPricelist("never", "USD", "Never USD");
        data.Assign("never", catalogId: CatalogZ, priority: -1, conditional: true);
        data.AddPrice("never", "p1", 10);
        data.AddPricelist("other", "USD", "Other USD");
        data.Assign("other", catalogId: CatalogX);
        data.AddPrice("other", "p1", 10);
        data.AddPricelist("eur", "EUR", "Base EUR");
        data.Assign("eur", storeId: StoreZ);
        data.AddPrice("eur", "p1", 10);

        // Act
        var findings = await CreateStorePart(data).CheckAsync(new StoreSetupContext { Store = data.GetStore(StoreZ) });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal(("pricing-no-price-list", McpFindingSeverities.Critical), (finding.Id, finding.Severity));
        Assert.Equal("No price list in USD is assigned to the store or to its catalog with dates covering today and a priority of 0 or more.",
            finding.Evidence);
    }

    // Price lists reach the store but none holds a price, with or without conditions: nobody can buy, so it is critical. The
    // finding names the list when only one reaches the store, however many times it is assigned; the prices of a list of a
    // priority below 0, which the storefront never picks, do not count.
    [Fact]
    public async Task CheckAsync_NoPriceListThatReachesTheStoreHoldsAPrice_IsCritical()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("vip", "USD", "VIP USD");
        data.Assign("vip", storeId: StoreX, priority: 20, conditional: true);
        data.Assign("vip", catalogId: CatalogX, priority: 5, conditional: true);
        data.AddPricelist("never", "USD", "Never USD");
        data.Assign("never", storeId: StoreX, priority: -1);
        data.AddPrice("never", "p1", 9);
        var part = CreateStorePart(data);
        var context = new StoreSetupContext { Store = data.GetStore(StoreX), Currency = "USD" };

        // Act
        var single = await part.CheckAsync(context);
        data.AddPricelist("base", "USD", "Base USD");
        data.Assign("base", catalogId: CatalogX, priority: 1);
        var several = await part.CheckAsync(context);

        // Assert
        Assert.Equal(["pricing-price-list-empty critical"], single.Select(x => $"{x.Id} {x.Severity}"));
        Assert.Equal("The price list 'VIP USD', the only one that reaches the store in USD, holds no price.", single[0].Evidence);
        Assert.Equal(["pricing-price-list-empty critical"], several.Select(x => $"{x.Id} {x.Severity}"));
        Assert.Equal(("The store's price lists in USD hold no price", "The price lists that reach the store in USD hold no price."),
            (several[0].Title, several[0].Evidence));
    }

    // A store priced by customer group lists only: the customers in the groups get prices, so no critical finding keeps the
    // store from opening; the others, guests included, get none, which is a warning. A price list of a priority below 0
    // does not count, its prices for every customer included.
    [Fact]
    public async Task CheckAsync_AStorePricedOnlyByListsWithConditions_WarnsOnly()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("dealers", "USD", "Dealers USD");
        data.Assign("dealers", catalogId: CatalogZ, priority: 5, conditional: true);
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
        Assert.Equal(("pricing-conditions-only", McpFindingSeverities.Warning), (finding.Id, finding.Severity));
        Assert.Equal("Every price list that reaches the store in USD has conditions.", finding.Evidence);
        Assert.Equal("Only customers who meet a price list's conditions get prices in USD; the others, guests included, see no price, and " +
            "the cart refuses the product.", finding.Why);
    }

    // A price list with conditions holds prices and the one without conditions none: only the customers who meet the
    // conditions get prices, a warning. Once a list without conditions holds a price, every customer gets one, even under a
    // list with conditions of a higher priority.
    [Fact]
    public async Task CheckAsync_PricesOnlyInAListWithConditions_WarnsUntilOneWithoutConditionsHoldsAPrice()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("vip", "USD", "VIP USD");
        data.Assign("vip", storeId: StoreX, priority: 20, conditional: true);
        data.AddPrice("vip", "p1", 8);
        data.AddPricelist("base", "USD", "Base USD");
        data.Assign("base", catalogId: CatalogX, priority: 1);
        var part = CreateStorePart(data);
        var context = new StoreSetupContext { Store = data.GetStore(StoreX), Currency = "USD" };

        // Act
        var groupsOnly = await part.CheckAsync(context);
        data.AddPrice("base", "p1", 10);
        var everyone = await part.CheckAsync(context);

        // Assert
        var finding = Assert.Single(groupsOnly);
        Assert.Equal(("pricing-conditions-only", McpFindingSeverities.Warning), (finding.Id, finding.Severity));
        Assert.Equal("No price list without conditions that reaches the store in USD holds a price, but one with conditions does.", finding.Evidence);
        Assert.Empty(everyone);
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

    // The prices are counted, not loaded, one price list at a time and each list once: those without conditions first, in
    // the evaluator's order, and the counting stops at the first list with prices. A store whose customers all get prices
    // counts no list with conditions.
    [Fact]
    public async Task CheckAsync_CountsOneListAtATime_ListsWithoutConditionsFirst()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("vip", "USD", "VIP USD");
        data.Assign("vip", storeId: StoreX, priority: 20, conditional: true);
        data.AddPrice("vip", "p1", 8);
        data.AddPricelist("special", "USD", "Special USD");
        data.Assign("special", storeId: StoreX, priority: 10);
        data.Assign("special", catalogId: CatalogX, priority: 10);
        data.AddPricelist("base", "USD", "Base USD");
        data.Assign("base", catalogId: CatalogX, priority: 1);
        data.AddPrice("base", "p1", 10);
        data.AddPricelist("outlet", "USD", "Outlet USD");
        data.Assign("outlet", storeId: StoreX);
        data.AddPrice("outlet", "p1", 7);

        // Act
        var findings = await CreateStorePart(data).CheckAsync(new StoreSetupContext { Store = data.GetStore(StoreX), Currency = "USD" });

        // Assert
        Assert.Empty(findings);
        Assert.Equal(["special 0", "base 0"], data.PriceSearches.Select(x => $"{string.Join(", ", x.PriceListIds)} {x.Take}"));
    }

    // In a currency other than the store's default one, each finding is a warning.
    [Fact]
    public async Task CheckAsync_InAnotherCurrency_WarnsOnly()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("usd", "USD", "Base USD");
        data.Assign("usd", catalogId: CatalogX);
        data.AddPrice("usd", "p1", 10);
        var part = CreateStorePart(data);
        var context = new StoreSetupContext { Store = data.GetStore(StoreX) };

        // Act
        var none = await part.CheckAsync(context);
        data.AddPricelist("vip-eur", "EUR", "VIP EUR");
        data.Assign("vip-eur", storeId: StoreX, conditional: true);
        var empty = await part.CheckAsync(context);
        data.AddPrice("vip-eur", "p1", 9);
        var groupsOnly = await part.CheckAsync(context);

        // Assert
        Assert.Equal(["pricing-no-price-list warning"], none.Select(x => $"{x.Id} {x.Severity}"));
        Assert.Equal(["pricing-price-list-empty warning"], empty.Select(x => $"{x.Id} {x.Severity}"));
        Assert.Equal(["pricing-conditions-only warning"], groupsOnly.Select(x => $"{x.Id} {x.Severity}"));
    }
}
