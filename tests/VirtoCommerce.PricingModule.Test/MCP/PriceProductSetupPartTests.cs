using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.PricingModule.Core.MCP.ProductSetup;
using VirtoCommerce.PricingModule.Data.MCP.ProductSetup;
using Xunit;
using static VirtoCommerce.PricingModule.Test.MCP.PricingSetupTestContext;
using static VirtoCommerce.PricingModule.Test.MCP.PricingSetupTestData;

namespace VirtoCommerce.PricingModule.Test.MCP;

// Pricing's "price" part of a product row over the test data: unless a test says otherwise, the price list 'Base USD' is
// assigned to the catalog X without conditions, so it reaches the stores X and Y.
[Trait("Category", "Unit")]
public class PriceProductSetupPartTests
{
    private const string Base = "base-usd";
    private const string BaseEur = "base-eur";
    private const string Clearance = "clearance";
    private const string Dealer = "dealer";

    // The permissions Catalog gives the catalog manager's role for the part: Pricing's own, and a new product's prices need
    // update, as they change like any other; pricing:create the part asks for only when its plan adds a price list.
    [Fact]
    public void Permissions_ArePricingsOwn_AndCreateNeedsUpdate()
    {
        // Act
        var permissions = CreatePart(new PricingSetupTestData()).Permissions;

        // Assert
        Assert.Equal(("pricing:read", "pricing:update", "pricing:update", (string)null),
            (permissions.Read, permissions.Update, permissions.Create, permissions.ScopeType));
    }

    // The shape Catalog's row reader repeats when a row's price cannot be read.
    [Fact]
    public void SectionType_DescribesTheSectionsShape()
    {
        // Act
        var description = CreatePart(new PricingSetupTestData()).SectionType.GetCustomAttribute<DescriptionAttribute>()?.Description;

        // Assert
        Assert.StartsWith("The product's prices in the store, in its default currency: { \"list\": 24.00, \"sale\": 21.00, \"tiers\"", description);
        Assert.Contains("Without price_list_id, the prices go into the price list the storefront takes the product's price from now; for a " +
            "product without one, into the price list every customer of the store gets, or a new one.", description);
    }

    [Fact]
    public void Section_ReadsAnObjectOrAList_AndNotesTheFieldsTheRowNames()
    {
        // Act
        var one = Read("""{ "list": 24, "tiers": [ { "quantity": 25, "list": 19 } ] }""");
        var two = Read("""[ { "currency": "USD", "sale": null }, { "currency": "EUR", "list": 22, "price_list_id": "eu" } ]""");

        // Assert
        var entry = Assert.Single(one.Prices);
        Assert.Equal((24m, true, false), (entry.List, entry.HasList, entry.HasSale));
        Assert.Equal((25, 19m), (entry.Tiers[0].Quantity, entry.Tiers[0].List));
        Assert.Equal(2, two.Prices.Count);
        Assert.Equal(((decimal?)null, false, true), (two.Prices[0].List, two.Prices[0].HasList, two.Prices[0].HasSale));
        Assert.Equal(("EUR", "eu"), (two.Prices[1].Currency, two.Prices[1].PriceListId));
    }

    // A solution's own entry type, installed over PriceSectionEntry, is what the section's entries are read as, one entry or a
    // list: its own field is read, not refused as unknown.
    [Fact]
    public void Section_ReadsItsEntriesAsTheTypeTheFactoryCreates()
    {
        // Arrange
        AbstractTypeFactory<PriceSectionEntry>.OverrideType<PriceSectionEntry, NotedPriceSectionEntry>();

        try
        {
            // Act
            var one = Read("""{ "list": 24, "note": "one" }""");
            var two = Read("""[ { "list": 24 }, { "currency": "EUR", "list": 22, "note": "two" } ]""");

            // Assert
            var entry = Assert.IsType<NotedPriceSectionEntry>(Assert.Single(one.Prices));
            Assert.Equal((24m, "one"), (entry.List, entry.Note));
            Assert.Equal([null, "two"], two.Prices.Select(x => Assert.IsType<NotedPriceSectionEntry>(x).Note));
        }
        finally
        {
            AbstractTypeFactory<PriceSectionEntry>.OverrideType<NotedPriceSectionEntry, PriceSectionEntry>();
        }
    }

    // A field the section does not have, or a value that is neither an object nor a list, refuses the row.
    [Theory]
    [InlineData("""{ "colour": "red" }""")]
    [InlineData("""[ { "list": 1, "price": 2 } ]""")]
    [InlineData("""{ "tiers": [ { "quantity": 5, "list": 1, "max": 9 } ] }""")]
    [InlineData("\"24\"")]
    public void Section_AnUnknownFieldOrAnotherShape_IsRefused(string json)
    {
        // Act & Assert
        Assert.ThrowsAny<JsonException>(() => Read(json));
    }

    // One currency is written as an object, several as a list, without the notes of which fields a row named.
    [Fact]
    public void Section_IsWrittenInTheShapeARowTakes()
    {
        // Act
        var one = JsonSerializer.Serialize(Read("""{ "list": 24 }"""), McpSerialization.Options);
        var two = JsonSerializer.Serialize(Read("""[ { "list": 24 }, { "currency": "EUR", "list": 22 } ]"""), McpSerialization.Options);

        // Assert
        Assert.Equal("""{"list":24}""", one);
        Assert.Equal("""[{"list":24},{"currency":"EUR","list":22}]""", two);
    }

    // A product's state: per store currency, the prices without dates of the price list the storefront takes its price from,
    // here the base one; a currency without one and a product without prices are left out.
    [Fact]
    public async Task GetStatesAsync_TheBaseListsPricesWithoutDates_InTheSectionsShape()
    {
        // Arrange
        var data = CreateData();
        data.AddPrice(Base, "p1", 9, startDate: DateTime.UtcNow.AddDays(-1));
        data.AddPrice(Base, "p1", 24, 21);
        data.AddPrice(Base, "p1", 17.5m, quantity: 100);
        data.AddPrice(Base, "p1", 19, quantity: 25);

        // Act
        var states = await CreatePart(data).GetStatesAsync(CreateContext(data, StoreX, Product("p1"), Product("p2")));

        // Assert
        var section = Assert.IsType<PriceProductSection>(Assert.Single(states).Value);
        var entry = Assert.Single(section.Prices);
        Assert.Equal(("USD", Base, 24m, 21m), (entry.Currency, entry.PriceListId, entry.List, entry.Sale));
        Assert.Equal([(25, 19m), (100, 17.5m)], entry.Tiers.Select(x => (x.Quantity, x.List)));
    }

    // The state sent back in a row changes nothing: of a product priced in the base list, and of one priced only in a lower
    // list.
    [Fact]
    public async Task PlanAsync_TheProductsStateSentBack_ChangesNothing()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        data.AddPrice(Base, "p1", 24, 21);
        data.AddPrice(Base, "p1", 19, quantity: 25);
        data.AddPrice(Clearance, "p2", 30, 27);
        data.AddPrice(Clearance, "p2", 28, quantity: 10);
        var part = CreatePart(data);
        var states = await part.GetStatesAsync(CreateContext(data, StoreX, Product("p1"), Product("p2")));
        var rows = new[]
        {
            CreateRow(1, "p1", "X-1", JsonSerializer.Serialize(states["p1"], McpSerialization.Options)),
            CreateRow(2, "p2", "X-2", JsonSerializer.Serialize(states["p2"], McpSerialization.Options)),
        };

        // Act
        var plans = await part.PlanAsync(CreateContext(data), rows);

        // Assert
        Assert.Equal(2, plans.Count);
        Assert.All(plans, x =>
        {
            Assert.Empty(x.Changes);
            Assert.Empty(x.Errors);
            Assert.Null(x.RequiredPermissions);
        });
    }

    // The state names the price list the storefront takes the product's price from: of a product the base list holds no
    // price for, the lower list that holds one, with its prices without dates.
    [Fact]
    public async Task GetStatesAsync_AProductPricedOnlyInALowerList_ShowsThatListsPrices()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        data.AddPrice(Clearance, "p1", 24, 21);
        data.AddPrice(Clearance, "p1", 19, quantity: 25);
        data.AddPrice(Base, "p2", 30);

        // Act
        var states = await CreatePart(data).GetStatesAsync(CreateContext(data, StoreX, Product("p1"), Product("p2")));

        // Assert
        var entry = Assert.Single(Assert.IsType<PriceProductSection>(states["p1"]).Prices);
        Assert.Equal(("USD", Clearance, 24m, 21m), (entry.Currency, entry.PriceListId, entry.List, entry.Sale));
        Assert.Equal([(25, 19m)], entry.Tiers.Select(x => (x.Quantity, x.List)));
        Assert.Equal(Base, Assert.Single(Assert.IsType<PriceProductSection>(states["p2"]).Prices).PriceListId);
    }

    // A row naming no price list changes the price the storefront shows, in the list it takes it from: of a product priced
    // only in a lower list, the preview starts from that list's price, list null removes the price there, and the quantity
    // prices that list keeps without a price for quantity 1 are warned of. The list is resolved as a named one: the preview
    // says how far it reaches and that a list of a higher priority holds prices.
    [Fact]
    public async Task PlanAsync_AProductPricedOnlyInALowerList_ChangesItsPriceThere()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        var changed = data.AddPrice(Clearance, "p1", 24, 21);
        var removed = data.AddPrice(Clearance, "p2", 30);
        data.AddPrice(Clearance, "p2", 28, quantity: 10);
        var rows = new[]
        {
            CreateRow(1, "p1", "X-1", """{ "list": 26 }"""),
            CreateRow(2, "p2", "X-2", """{ "list": null }"""),
        };

        // Act
        var plans = (await CreatePart(data).PlanAsync(CreateContext(data), rows)).Cast<PricePartPlan>().ToList();

        // Assert
        Assert.All(plans, x => Assert.Empty(x.Errors));
        Assert.Equal(["price.USD.list: 24 -> 26"], Changes(plans[0]));
        var saved = Assert.Single(plans[0].SavedPrices);
        Assert.Equal((changed.Id, Clearance, 26m, 21m), (saved.Id, saved.PricelistId, saved.List, saved.Sale));
        Assert.Contains("Prices in USD go into the price list 'Clearance USD', assigned to the store: it reaches this store only.", plans[0].Warnings);
        Assert.Contains("1 price list without conditions and a higher priority gives every customer of the store its prices in USD for the products " +
            "it holds.", plans[0].Warnings);
        Assert.Equal(["price.USD.list: 30 -> "], Changes(plans[1]));
        Assert.Equal(removed.Id, Assert.Single(plans[1].DeletedPrices).Id);
        Assert.Contains("SKU 'X-2' has quantity prices in USD but no price for quantity 1, the storefront's base price.", plans[1].Warnings);
    }

    // Of a product without a price for quantity 1, the storefront shows the price of its lowest quantity, from the list the
    // evaluator selects it from: the state names that list with the product's prices there, also when the price of a larger
    // quantity comes from another list. Sent back in a row, the state changes nothing.
    [Fact]
    public async Task GetStatesAsync_AProductPricedOnlyByQuantity_ShowsTheListOfItsLowestQuantitysPrice()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        data.AddPrice(Clearance, "p1", 9, quantity: 10);
        data.AddPrice(Clearance, "p1", 8, quantity: 25);
        // The price for 10 comes from 'Clearance USD', the one for 25 from 'Base USD', of a higher priority.
        data.AddPrice(Clearance, "p2", 9, quantity: 10);
        data.AddPrice(Base, "p2", 8, quantity: 25);
        var part = CreatePart(data);

        // Act
        var states = await part.GetStatesAsync(CreateContext(data, StoreX, Product("p1"), Product("p2")));
        var plans = await part.PlanAsync(CreateContext(data),
        [
            CreateRow(1, "p1", "X-1", JsonSerializer.Serialize(states["p1"], McpSerialization.Options)),
            CreateRow(2, "p2", "X-2", JsonSerializer.Serialize(states["p2"], McpSerialization.Options)),
        ]);

        // Assert
        var entry = Assert.Single(Assert.IsType<PriceProductSection>(states["p1"]).Prices);
        Assert.Equal(("USD", Clearance, (decimal?)null, (decimal?)null), (entry.Currency, entry.PriceListId, entry.List, entry.Sale));
        Assert.Equal([(10, 9m), (25, 8m)], entry.Tiers.Select(x => (x.Quantity, x.List)));
        var other = Assert.Single(Assert.IsType<PriceProductSection>(states["p2"]).Prices);
        Assert.Equal(Clearance, other.PriceListId);
        Assert.Equal([(10, 9m)], other.Tiers.Select(x => (x.Quantity, x.List)));
        Assert.All(plans, x =>
        {
            Assert.Empty(x.Errors);
            Assert.Empty(x.Changes);
        });
    }

    // A row's list price for a product priced only by quantity goes into the list of its quantity prices, which stay: in the
    // base list of a higher priority, the new price would make the storefront ignore them. Applied, the state shows that
    // list with the new price and the quantity prices.
    [Fact]
    public async Task PlanAsync_And_ApplyAsync_AProductPricedOnlyByQuantity_GetsItsPriceForQuantity1InTheListOfItsQuantityPrices()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        data.AddPrice(Clearance, "p1", 9, quantity: 10);
        var part = CreatePart(data);
        var row = CreateRow(1, "p1", "X-1", """{ "list": 12 }""");

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await part.PlanAsync(CreateContext(data), [row])));
        row.Plans[PriceProductSetupPart.PartName] = plan;
        await part.ApplyAsync(CreateContext(data), [row]);
        var state = Assert.IsType<PriceProductSection>((await part.GetStatesAsync(CreateContext(data, StoreX, Product("p1"))))["p1"]);

        // Assert
        Assert.Empty(plan.Errors);
        Assert.Equal(["price.USD.list:  -> 12"], Changes(plan));
        var saved = Assert.Single(plan.SavedPrices);
        Assert.Equal((Clearance, 1), (saved.PricelistId, saved.MinQuantity));
        Assert.Empty(plan.DeletedPrices);
        Assert.Contains("Prices in USD go into the price list 'Clearance USD', assigned to the store: it reaches this store only.", plan.Warnings);
        Assert.DoesNotContain(plan.Warnings, x => x.Contains("no price for quantity 1", StringComparison.Ordinal));
        var entry = Assert.Single(state.Prices);
        Assert.Equal((Clearance, 12m), (entry.PriceListId, entry.List));
        Assert.Equal([(10, 9m)], entry.Tiers.Select(x => (x.Quantity, x.List)));
    }

    // The quantity prices of a product priced only by quantity change in the list that holds them, and the warning of
    // quantity prices without a price for quantity 1 reads that list.
    [Fact]
    public async Task PlanAsync_AProductPricedOnlyByQuantity_ChangesItsQuantityPricesInTheirList()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        var tier = data.AddPrice(Clearance, "p1", 9, quantity: 10);

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await CreatePart(data).PlanAsync(CreateContext(data),
            [CreateRow(1, "p1", "X-1", """{ "tiers": [ { "quantity": 10, "list": 8 } ] }""")])));

        // Assert
        Assert.Empty(plan.Errors);
        Assert.Equal(["price.USD.tiers: 10: 9.00 -> 10: 8.00"], Changes(plan));
        Assert.Equal((tier.Id, Clearance), (Assert.Single(plan.SavedPrices).Id, plan.SavedPrices[0].PricelistId));
        Assert.Contains("SKU 'X-1' has quantity prices in USD but no price for quantity 1, the storefront's base price.", plan.Warnings);
    }

    // Of price lists of the same priority, the storefront takes the cheaper price: the state and a row naming no price list
    // take the list that holds it, though another list is the base one.
    [Fact]
    public async Task PlanAsync_OfListsOfTheSamePriority_TheOneWithTheCheaperPriceIsTheTarget()
    {
        // Arrange
        var data = CreateData();
        // The base list's priority, with an assignment name after the base list's in the evaluator's order (name, descending):
        // 'Base USD' stays the base list.
        data.AddPricelist(Dealer, "USD", "Dealer USD");
        data.Assign(Dealer, catalogId: CatalogX, name: "A dealer");
        data.AddPrice(Base, "p1", 24);
        var cheaper = data.AddPrice(Dealer, "p1", 22);
        var part = CreatePart(data);

        // Act
        var state = Assert.IsType<PriceProductSection>((await part.GetStatesAsync(CreateContext(data, StoreX, Product("p1"))))["p1"]);
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await part.PlanAsync(CreateContext(data), [CreateRow(1, "p1", "X-1", """{ "list": 21 }""")])));

        // Assert
        var entry = Assert.Single(state.Prices);
        Assert.Equal((Dealer, 22m), (entry.PriceListId, entry.List));
        Assert.Equal(["price.USD.list: 22 -> 21"], Changes(plan));
        Assert.Equal((cheaper.Id, Dealer), (Assert.Single(plan.SavedPrices).Id, plan.SavedPrices[0].PricelistId));
    }

    // Of undated prices in lists of the same priority, the storefront shows the lower one, comparing the lower of list and
    // sale: a row's new price for quantity 1 above the price of another such list without conditions is warned of, with that
    // list and its price; a new price below it, or of the same amount, is not. Those lists' prices come in the call's one
    // price search.
    [Fact]
    public async Task PlanAsync_ANewPriceAboveTheOneOfAListOfTheSamePriority_IsWarnedOf()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        data.AddPricelist(Dealer, "USD", "Dealer USD");
        data.Assign(Dealer, catalogId: CatalogX, priority: 1, name: "A dealer");
        // 'Base USD' holds the lower price of each product: it is the list the storefront takes their prices from.
        data.AddPrice(Base, "p1", 10);
        data.AddPrice(Base, "p2", 10);
        data.AddPrice(Base, "p3", 10);
        data.AddPrice(Base, "p4", 10);
        data.AddPrice(Dealer, "p1", 12);
        data.AddPrice(Dealer, "p2", 12);
        data.AddPrice(Dealer, "p3", 12);
        data.AddPrice(Dealer, "p4", 15, sale: 12);
        var rows = new[]
        {
            CreateRow(1, "p1", "X-1", """{ "list": 13 }"""),
            CreateRow(2, "p2", "X-2", """{ "list": 11 }"""),
            CreateRow(3, "p3", "X-3", """{ "list": 12 }"""),
            CreateRow(4, "p4", "X-4", """{ "list": 13 }"""),
        };

        // Act
        var plans = (await CreatePart(data).PlanAsync(CreateContext(data), rows)).Cast<PricePartPlan>().ToList();

        // Assert
        Assert.All(plans, x => Assert.Equal(Base, Assert.Single(x.SavedPrices).PricelistId));
        Assert.Contains("The price list 'Dealer USD' has the same priority and a lower price of SKU 'X-1' in USD, 12.00: the storefront shows that one.",
            plans[0].Warnings);
        Assert.DoesNotContain(plans[1].Warnings, x => x.Contains("the same priority", StringComparison.Ordinal));
        Assert.DoesNotContain(plans[2].Warnings, x => x.Contains("the same priority", StringComparison.Ordinal));
        Assert.Contains("The price list 'Dealer USD' has the same priority and a lower price of SKU 'X-4' in USD, 15.00 (sale 12.00): the storefront " +
            "shows that one.", plans[3].Warnings);
        Assert.Equal([Base, Dealer], Assert.Single(data.PriceSearches).PriceListIds.Order());
    }

    // The storefront compares the prices of lists of the same priority only, and a list with conditions gives its prices to
    // some customers only: a lower price in a list of a lower priority, or in a list of the same priority with conditions, is
    // not warned of.
    [Fact]
    public async Task PlanAsync_ALowerPriceInAListOfAnotherPriorityOrWithConditions_IsNotWarnedOf()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        data.AddPricelist("vip", "USD", "VIP USD");
        data.Assign("vip", storeId: StoreX, priority: 1, conditional: true);
        data.AddPrice(Base, "p1", 10);
        data.AddPrice(Clearance, "p1", 5);
        data.AddPrice("vip", "p1", 5);

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await CreatePart(data).PlanAsync(CreateContext(data),
            [CreateRow(1, "p1", "X-1", """{ "list": 13 }""")])));

        // Assert
        Assert.Equal(["price.USD.list: 10 -> 13"], Changes(plan));
        Assert.DoesNotContain(plan.Warnings, x => x.Contains("the same priority", StringComparison.Ordinal));
    }

    // The storefront takes a product's price from the list of the highest priority that holds one, though a lower list is
    // cheaper: a product the base list holds a price for changes there, and one only a lower list holds changes in that list.
    // The lists are found with one evaluation per currency for the call.
    [Fact]
    public async Task PlanAsync_AProductInTheBaseListAndALowerOne_ChangesInTheBaseList()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        var inBase = data.AddPrice(Base, "p1", 24);
        data.AddPrice(Clearance, "p1", 20);
        var inClearance = data.AddPrice(Clearance, "p2", 30);
        var rows = new[]
        {
            CreateRow(1, "p1", "X-1", """{ "list": 25 }"""),
            CreateRow(2, "p2", "X-2", """{ "list": 25 }"""),
        };

        // Act
        var plans = (await CreatePart(data).PlanAsync(CreateContext(data), rows)).Cast<PricePartPlan>().ToList();

        // Assert
        Assert.Equal(["price.USD.list: 24 -> 25"], Changes(plans[0]));
        Assert.Equal((inBase.Id, Base), (Assert.Single(plans[0].SavedPrices).Id, plans[0].SavedPrices[0].PricelistId));
        Assert.Equal(["price.USD.list: 30 -> 25"], Changes(plans[1]));
        Assert.Equal((inClearance.Id, Clearance), (Assert.Single(plans[1].SavedPrices).Id, plans[1].SavedPrices[0].PricelistId));
        Assert.Equal(["p1", "p2"], Assert.Single(data.EvaluationContexts).ProductIds);
    }

    // The storefront gives a variation without prices its main product's price, which is not the variation's own: the
    // variation has no state, and a row naming no price list gives it prices in the base list, while its main product's
    // change in the lower list that holds them.
    [Fact]
    public async Task GetStatesAsync_And_PlanAsync_AVariationWithOnlyItsMainProductsPrice_TakesTheBaseList()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        data.AddPrice(Clearance, "main", 30);
        data.MainProductIds["v1"] = "main";
        var part = CreatePart(data);
        var rows = new[]
        {
            CreateRow(1, "main", "MAIN", """{ "list": 31 }"""),
            CreateRow(2, "v1", "V-1", """{ "list": 29 }"""),
        };

        // Act
        var states = await part.GetStatesAsync(CreateContext(data, StoreX, Product("main"), Product("v1")));
        var plans = (await part.PlanAsync(CreateContext(data), rows)).Cast<PricePartPlan>().ToList();

        // Assert
        Assert.Equal(Clearance, Assert.Single(Assert.IsType<PriceProductSection>(states["main"]).Prices).PriceListId);
        Assert.False(states.ContainsKey("v1"));
        Assert.Equal(["price.USD.list: 30 -> 31"], Changes(plans[0]));
        Assert.Equal(["price.USD.list:  -> 29"], Changes(plans[1]));
        Assert.Equal((Base, "v1"), (Assert.Single(plans[1].SavedPrices).PricelistId, plans[1].SavedPrices[0].ProductId));
    }

    // A new product has no price the storefront takes: its prices go into the base list, while an existing product's prices
    // of the same call go into the lower list the storefront takes that product's price from.
    [Fact]
    public async Task PlanAsync_ANewProduct_GetsItsPricesInTheBaseList_BesideAProductPricedInALowerList()
    {
        // Arrange
        var data = CreateData(basePriority: 1);
        AddClearance(data);
        data.AddPrice(Clearance, "p1", 24);
        var rows = new[]
        {
            CreateRow(1, "p1", "X-1", """{ "list": 25 }"""),
            CreateRow(2, "p-new", "NEW-1", """{ "list": 10 }""", isNew: true),
        };

        // Act
        var plans = (await CreatePart(data).PlanAsync(CreateContext(data), rows)).Cast<PricePartPlan>().ToList();

        // Assert
        Assert.Equal(["price.USD.list: 24 -> 25"], Changes(plans[0]));
        Assert.Equal(Clearance, Assert.Single(plans[0].SavedPrices).PricelistId);
        Assert.Equal(["price.USD.list:  -> 10"], Changes(plans[1]));
        Assert.Equal(Base, Assert.Single(plans[1].SavedPrices).PricelistId);
        Assert.Contains("Prices in USD go into the price list 'Base USD', assigned to the store's catalog: it reaches this store and 1 other store.",
            plans[1].Warnings);
    }

    // A new product gets list, sale and its quantity prices in the base price list, and the plan says how far they reach.
    [Fact]
    public async Task PlanAsync_ANewProduct_GetsItsPricesInTheBaseList()
    {
        // Arrange
        var data = CreateData();
        var row = CreateRow(1, "p-new", "NEW-1", """{ "list": 24, "sale": 21, "tiers": [ { "quantity": 25, "list": 19 } ] }""", isNew: true);

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await CreatePart(data).PlanAsync(CreateContext(data), [row])));

        // Assert
        Assert.Empty(plan.Errors);
        Assert.Equal(["price.USD.list:  -> 24", "price.USD.sale:  -> 21", "price.USD.tiers:  -> 25: 19.00"], Changes(plan));
        Assert.Equal(["pricing:update"], plan.RequiredPermissions);
        Assert.Contains("Prices in USD go into the price list 'Base USD', assigned to the store's catalog: it reaches this store and 1 other store.", plan.Warnings);
        Assert.All(plan.SavedPrices, x => Assert.Equal((Base, "p-new", "USD"), (x.PricelistId, x.ProductId, x.Currency)));
        Assert.Equal([1, 25], plan.SavedPrices.Select(x => x.MinQuantity));
        Assert.Empty(data.Writes);
    }

    // An existing product changes only in the fields its row names: sale null removes the sale price, list null the price.
    [Fact]
    public async Task PlanAsync_AnExistingProduct_ChangesOnlyTheFieldsTheRowNames()
    {
        // Arrange
        var data = CreateData();
        data.AddPrice(Base, "p1", 24, 21);
        data.AddPrice(Base, "p2", 30, 25);
        data.AddPrice(Base, "p3", 40, 35);
        var rows = new[]
        {
            CreateRow(1, "p1", "X-1", """{ "list": 26 }"""),
            CreateRow(2, "p2", "X-2", """{ "sale": null }"""),
            CreateRow(3, "p3", "X-3", """{ "list": null }"""),
        };

        // Act
        var plans = (await CreatePart(data).PlanAsync(CreateContext(data), rows)).Cast<PricePartPlan>().ToList();

        // Assert
        Assert.Equal(["price.USD.list: 24 -> 26"], Changes(plans[0]));
        Assert.Equal((26m, 21m), (plans[0].SavedPrices[0].List, plans[0].SavedPrices[0].Sale));
        Assert.Equal(["price.USD.sale: 25 -> "], Changes(plans[1]));
        Assert.Equal(["price.USD.list: 40 -> ", "price.USD.sale: 35 -> "], Changes(plans[2]));
        Assert.Equal("price-3", Assert.Single(plans[2].DeletedPrices).Id);
        Assert.Empty(plans[2].SavedPrices);
    }

    // PriceSearchService caches a search's result whole, so a later search returns the same price objects, whatever clone
    // asks. Planned again, as the approved run plans the rows of the dry run, the change is found again, and the stored
    // prices keep their values until the change is applied.
    [Fact]
    public async Task PlanAsync_PlannedAgain_FindsTheSameChange_WhenTheSearchReturnsTheStoredPrices()
    {
        // Arrange
        var data = CreateData();
        data.SearchReturnsStoredPrices = true;
        data.AddPrice(Base, "p1", 24, 21);
        data.AddPrice(Base, "p1", 20, quantity: 10);
        var part = CreatePart(data);
        const string json = """{ "list": 26, "tiers": [ { "quantity": 10, "list": 18 } ] }""";

        // Act
        var dryRun = Assert.IsType<PricePartPlan>(Assert.Single(await part.PlanAsync(CreateContext(data), [CreateRow(1, "p1", "X-1", json)])));
        var approvedRun = Assert.IsType<PricePartPlan>(Assert.Single(await part.PlanAsync(CreateContext(data), [CreateRow(1, "p1", "X-1", json)])));

        // Assert
        string[] changes = ["price.USD.list: 24 -> 26", "price.USD.tiers: 10: 20.00 -> 10: 18.00"];
        Assert.Equal(changes, Changes(dryRun));
        Assert.Equal(changes, Changes(approvedRun));
        Assert.Equal(2, approvedRun.SavedPrices.Count);
        Assert.Equal([(1, 24m), (10, 20m)], data.Prices.OrderBy(x => x.MinQuantity).Select(x => (x.MinQuantity, x.List)));
    }

    // The tiers are the complete list of quantity prices: matched by quantity, a new quantity added, a left-out one removed;
    // applied, each quantity keeps one price.
    [Fact]
    public async Task PlanAsync_And_ApplyAsync_TheTiersAreTheCompleteListOfQuantityPrices()
    {
        // Arrange
        var data = CreateData();
        data.AddPrice(Base, "p1", 24);
        data.AddPrice(Base, "p1", 20, quantity: 10);
        data.AddPrice(Base, "p1", 19, quantity: 25);
        data.AddPrice(Base, "p2", 30);
        data.AddPrice(Base, "p2", 28, quantity: 10);
        var part = CreatePart(data);
        var rows = new[]
        {
            CreateRow(1, "p1", "X-1", """{ "tiers": [ { "quantity": 25, "list": 18 }, { "quantity": 100, "list": 17.5, "sale": 16 } ] }"""),
            CreateRow(2, "p2", "X-2", """{ "tiers": [] }"""),
        };

        // Act
        var plans = (await part.PlanAsync(CreateContext(data), rows)).Cast<PricePartPlan>().ToList();
        rows[0].Plans[PriceProductSetupPart.PartName] = plans[0];
        rows[1].Plans[PriceProductSetupPart.PartName] = plans[1];
        await part.ApplyAsync(CreateContext(data), rows);
        var repeat = await part.PlanAsync(CreateContext(data), [CreateRow(1, "p1", "X-1", """{ "tiers": [ { "quantity": 25, "list": 18 }, { "quantity": 100, "list": 17.5, "sale": 16 } ] }""")]);

        // Assert
        Assert.Equal(["price.USD.tiers: 10: 20.00, 25: 19.00 -> 25: 18.00, 100: 17.50 (sale 16.00)"], Changes(plans[0]));
        Assert.Equal(["price.USD.tiers: 10: 28.00 -> "], Changes(plans[1]));
        Assert.Equal(["save prices p1 USD 25, p1 USD 100", "delete prices price-2, price-5"], data.Writes);
        Assert.Equal([(1, 24m), (25, 18m), (100, 17.5m)], data.Prices.Where(x => x.ProductId == "p1").OrderBy(x => x.MinQuantity).Select(x => (x.MinQuantity, x.List)));
        var repeated = Assert.IsType<PricePartPlan>(Assert.Single(repeat));
        Assert.Empty(repeated.Changes);
        Assert.Empty(repeated.SavedPrices);
        Assert.Empty(repeated.DeletedPrices);
    }

    // A quantity has one price: of two prices for a quantity the tiers keep, the first the search returns is the tier's and
    // the other is deleted. The product's state sent back plans that deletion once; applied, a repeat plans nothing.
    [Fact]
    public async Task PlanAsync_And_ApplyAsync_ASecondPriceForAQuantityTheTiersKeep_IsDeleted()
    {
        // Arrange
        var data = CreateData();
        data.AddPrice(Base, "p1", 24);
        data.AddPrice(Base, "p1", 19, quantity: 25);
        data.AddPrice(Base, "p1", 18, quantity: 25);
        var part = CreatePart(data);
        var state = Assert.IsType<PriceProductSection>((await part.GetStatesAsync(CreateContext(data, StoreX, Product("p1"))))["p1"]);
        var json = JsonSerializer.Serialize(state, McpSerialization.Options);
        var row = CreateRow(1, "p1", "X-1", json);

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await part.PlanAsync(CreateContext(data), [row])));
        row.Plans[PriceProductSetupPart.PartName] = plan;
        await part.ApplyAsync(CreateContext(data), [row]);
        var repeat = Assert.IsType<PricePartPlan>(Assert.Single(await part.PlanAsync(CreateContext(data), [CreateRow(1, "p1", "X-1", json)])));

        // Assert
        // The search returns the price of 18 first: the state shows it, and the plan keeps it.
        var tier = Assert.Single(Assert.Single(state.Prices).Tiers);
        Assert.Equal((25, 18m), (tier.Quantity, tier.List));
        Assert.Equal("price-2", Assert.Single(plan.DeletedPrices).Id);
        Assert.Empty(plan.SavedPrices);
        Assert.Equal(["price.USD.tiers: 25: 18.00, 25: 19.00 -> 25: 18.00"], Changes(plan));
        Assert.Equal(["delete prices price-2"], data.Writes);
        Assert.Equal([(1, 24m), (25, 18m)], data.Prices.OrderBy(x => x.MinQuantity).Select(x => (x.MinQuantity, x.List)));
        Assert.Empty(repeat.Changes);
        Assert.Empty(repeat.SavedPrices);
        Assert.Empty(repeat.DeletedPrices);
    }

    // What a price cannot be refuses its row, with the reason.
    [Theory]
    [InlineData("""{ "tiers": [ { "quantity": 1, "list": 5 } ] }""", "Each quantity price in USD names a quantity above 1")]
    [InlineData("""{ "tiers": [ { "quantity": 5, "list": 5 }, { "quantity": 5, "list": 4 } ] }""", "Two quantity prices in USD for quantity 5: a quantity has one price.")]
    [InlineData("""{ "list": 0 }""", "The price in USD for quantity 1 is refused: ")]
    [InlineData("""{ "list": 10, "sale": 12 }""", "The price in USD for quantity 1 is refused: ")]
    [InlineData("""{ "tiers": [ { "quantity": 5, "list": 0 } ] }""", "The price in USD for quantity 5 is refused: ")]
    [InlineData("""{ "currency": "GBP", "list": 10 }""", "Store 'store-x' does not sell in GBP: its currencies are USD, EUR.")]
    [InlineData("""[ { "list": 10 }, { "currency": "usd", "list": 11 } ]""", "Two prices in USD: a row has one price per currency.")]
    [InlineData("""{ "sale": 5 }""", "SKU 'NEW-1' has no price in USD yet: a sale price needs a list price too.")]
    [InlineData("""{ "list": null, "sale": 5 }""", "list: null removes the price in USD, so it takes no sale price.")]
    [InlineData("""{ "price_list_id": "other", "list": 10 }""", "Price list 'other' does not reach store 'store-x' in USD: its customers would not see the price.")]
    public async Task PlanAsync_WhatAPriceCannotBe_RefusesItsRow(string json, string error)
    {
        // Arrange
        var data = CreateData();
        data.AddPricelist("other", "USD");
        data.Assign("other", storeId: StoreZ);

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await CreatePart(data).PlanAsync(CreateContext(data), [CreateRow(1, "p-new", "NEW-1", json, isNew: true)])));

        // Assert
        Assert.Contains(plan.Errors, x => x.StartsWith(error, StringComparison.Ordinal));
        Assert.Empty(plan.SavedPrices);
    }

    // A price list the row names is taken when it reaches the store in the currency with a priority of 0 or more, whatever its
    // conditions.
    [Fact]
    public async Task PlanAsync_APriceListTheRowNames_IsTakenWhenItReachesTheStore()
    {
        // Arrange
        var data = CreateData();
        data.AddPricelist("vip", "USD", "VIP USD");
        data.Assign("vip", storeId: StoreX, priority: 10, conditional: true);
        data.Assign("vip", storeId: StoreY, priority: 10, conditional: true);

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await CreatePart(data).PlanAsync(CreateContext(data),
            [CreateRow(1, "p-new", "NEW-1", """{ "price_list_id": "vip", "list": 10 }""", isNew: true)])));

        // Assert
        Assert.Empty(plan.Errors);
        Assert.Equal("vip", Assert.Single(plan.SavedPrices).PricelistId);
        Assert.Contains("Prices in USD go into the price list 'VIP USD', assigned to the store: it reaches this store and 1 other store.", plan.Warnings);
        // The list's own conditions are no other list's: nothing of a higher priority is warned of.
        Assert.DoesNotContain(plan.Warnings, x => x.Contains("with conditions", StringComparison.Ordinal));
    }

    // The storefront takes no price from a price list of a priority below 0: a list the row names that reaches the store
    // only so is refused, and one that also reaches it with a priority of 0 or more is taken.
    [Fact]
    public async Task PlanAsync_APriceListTheRowNames_ReachingTheStoreOnlyWithAPriorityBelow0_IsRefused()
    {
        // Arrange
        var data = CreateData();
        data.AddPricelist("never", "USD", "Never USD");
        data.Assign("never", storeId: StoreX, priority: -1);
        data.Assign("never", catalogId: CatalogX, priority: -5);
        data.AddPricelist("mixed", "USD", "Mixed USD");
        data.Assign("mixed", storeId: StoreX, priority: -1);
        data.Assign("mixed", catalogId: CatalogX);

        // Act
        var plans = (await CreatePart(data).PlanAsync(CreateContext(data),
        [
            CreateRow(1, "p-new", "NEW-1", """{ "price_list_id": "never", "list": 10 }""", isNew: true),
            CreateRow(2, "p-new2", "NEW-2", """{ "price_list_id": "mixed", "list": 10 }""", isNew: true),
        ])).Cast<PricePartPlan>().ToList();

        // Assert
        Assert.Equal("Price list 'never' reaches store 'store-x' in USD only with a priority below 0: its customers would not see the price.",
            Assert.Single(plans[0].Errors));
        Assert.Empty(plans[0].SavedPrices);
        Assert.Empty(plans[1].Errors);
        Assert.Equal("mixed", Assert.Single(plans[1].SavedPrices).PricelistId);
    }

    // A price list the row names under a list without conditions and of a higher priority is warned of: every customer gets
    // that list's prices for the products it holds. The list of the highest priority is warned of nothing.
    [Fact]
    public async Task PlanAsync_APriceListTheRowNames_UnderAHigherOneWithoutConditions_IsWarnedOf()
    {
        // Arrange
        var data = CreateData();
        data.AddPricelist("outlet", "USD", "Outlet USD");
        data.Assign("outlet", storeId: StoreX, priority: 5);

        // Act
        var plans = await CreatePart(data).PlanAsync(CreateContext(data),
        [
            CreateRow(1, "p-new", "NEW-1", """{ "price_list_id": "base-usd", "list": 10 }""", isNew: true),
            CreateRow(2, "p-new2", "NEW-2", """{ "price_list_id": "outlet", "list": 10 }""", isNew: true),
        ]);

        // Assert
        Assert.Empty(plans[0].Errors);
        Assert.Contains("1 price list without conditions and a higher priority gives every customer of the store its prices in USD for the products " +
            "it holds.", plans[0].Warnings);
        Assert.Empty(plans[1].Errors);
        Assert.DoesNotContain(plans[1].Warnings, x => x.Contains("a higher priority", StringComparison.Ordinal));
    }

    // The base list: the first without conditions and with a priority of 0 or more, by priority, then name, descending, among
    // the assignments of the store and its catalog with dates covering now; lists with conditions and a higher priority are
    // named as a warning.
    [Fact]
    public async Task PlanAsync_TheBaseList_IsTheFirstWithoutConditions_InTheStorefrontsOrder()
    {
        // Arrange
        var data = new PricingSetupTestData();
        data.AddPricelist("vip", "USD", "VIP USD");
        data.Assign("vip", storeId: StoreX, priority: 10, conditional: true);
        data.AddPricelist("ended", "USD", "Ended USD");
        data.Assign("ended", storeId: StoreX, priority: 9, endDate: DateTime.UtcNow.AddDays(-1));
        data.AddPricelist("negative", "USD", "Negative USD");
        data.Assign("negative", storeId: StoreX, priority: -1);
        data.AddPricelist("a", "USD", "A USD");
        data.Assign("a", catalogId: CatalogX, priority: 7, name: "A");
        data.AddPricelist("b", "USD", "B USD");
        data.Assign("b", storeId: StoreX, priority: 5, name: "B");
        data.AddPricelist("c", "USD", "C USD");
        data.Assign("c", storeId: StoreX, priority: 7, name: "C");
        data.AddPricelist("eur", "EUR", "Base EUR");
        data.Assign("eur", storeId: StoreX, priority: 20);

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await CreatePart(data).PlanAsync(CreateContext(data),
            [CreateRow(1, "p-new", "NEW-1", """{ "list": 10 }""", isNew: true)])));

        // Assert
        // Priority 7 before 5, and of the two lists of priority 7 the name that sorts last.
        Assert.Equal("c", Assert.Single(plan.SavedPrices).PricelistId);
        Assert.Contains("1 price list with conditions and a higher priority may give some customers of the store another price in USD.", plan.Warnings);
    }

    // No price list without conditions in the currency: a new one for the store only, created once for the call's rows.
    [Fact]
    public async Task PlanAsync_And_ApplyAsync_NoPriceListInTheCurrency_CreatesOneForTheStoreOnly()
    {
        // Arrange
        var data = CreateData();
        var part = CreatePart(data);
        var rows = new[]
        {
            CreateRow(1, "p1", "X-1", """{ "currency": "EUR", "list": 22 }"""),
            CreateRow(2, "p2", "X-2", """{ "currency": "eur", "list": 23 }"""),
        };

        // Act
        var plans = (await part.PlanAsync(CreateContext(data), rows)).Cast<PricePartPlan>().ToList();
        rows[0].Plans[PriceProductSetupPart.PartName] = plans[0];
        rows[1].Plans[PriceProductSetupPart.PartName] = plans[1];
        await part.ApplyAsync(CreateContext(data), rows);

        // Assert
        Assert.Equal(["price.EUR.list:  -> 22", "price.EUR.price_list:  -> Store X EUR (new)"], Changes(plans[0]));
        Assert.Equal(["pricing:update", "pricing:create"], plans[0].RequiredPermissions);
        Assert.Contains("Creates the price list 'Store X EUR' and assigns it to the store 'Store X' only, so the other stores of its catalog are not " +
            "affected.", plans[0].Warnings);
        Assert.Equal(["save price lists Store X EUR", "save assignments Store X EUR to store-x priority 1", "save prices p1 EUR 1, p2 EUR 1"], data.Writes);
        var assignment = data.Assignments.Single(x => x.StoreId == StoreX);
        Assert.Equal(data.Pricelists.Single(x => x.Name == "Store X EUR").Id, assignment.PricelistId);
        Assert.False(CreateStorePricelists(data).HasConditions(assignment));
    }

    // A price list's name and an assignment's take 128 characters: of a long store name, the new list's name takes what fits
    // beside the currency. The warning names the store whole.
    [Fact]
    public async Task PlanAsync_ANewPriceListOfAStoreWithALongName_GetsANameThatFits()
    {
        // Arrange
        var data = CreateData();
        var storeName = "Store " + new string('X', 122);
        data.GetStore(StoreX).Name = storeName;

        // Act
        var plan = Assert.IsType<PricePartPlan>(Assert.Single(await CreatePart(data).PlanAsync(CreateContext(data),
            [CreateRow(1, "p1", "X-1", """{ "currency": "EUR", "list": 22 }""")])));

        // Assert
        Assert.Empty(plan.Errors);
        var name = Assert.Single(plan.NewPricelists).Name;
        Assert.Equal(128, name.Length);
        Assert.Equal($"{storeName[..124]} EUR", name);
        Assert.Equal(name, Assert.Single(plan.NewAssignments).Name);
        Assert.Contains($"Creates the price list '{name}' and assigns it to the store '{storeName}' only, so the other stores of its catalog are not " +
            "affected.", plan.Warnings);
    }

    // A second price for quantity 1 in the list, and quantity prices without a price for quantity 1, are warned of.
    [Fact]
    public async Task PlanAsync_WarnsOfASecondPriceForQuantity1_AndOfQuantityPricesWithoutOne()
    {
        // Arrange
        var data = CreateData();
        data.AddPrice(Base, "p1", 24);
        data.AddPrice(Base, "p1", 23);

        // Act
        var plans = await CreatePart(data).PlanAsync(CreateContext(data),
        [
            CreateRow(1, "p1", "X-1", """{ "list": 25 }"""),
            CreateRow(2, "p2", "X-2", """{ "tiers": [ { "quantity": 10, "list": 9 } ] }"""),
        ]);

        // Assert
        Assert.Contains("The price list 'Base USD' holds 2 prices of SKU 'X-1' for quantity 1: the first one changes, the others stay as they are.", plans[0].Warnings);
        // The first the search returns: PriceSearchService sorts by list price, so the price of 23.
        Assert.Equal("price-2", Assert.Single(((PricePartPlan)plans[0]).SavedPrices).Id);
        Assert.Contains("SKU 'X-2' has quantity prices in USD but no price for quantity 1, the storefront's base price.", plans[1].Warnings);
    }

    // The warning follows the prices after the plan, whether the row names tiers or not: removing the price for quantity 1
    // of a product that keeps its quantity prices is warned of; removing it with them, or of a product without them, is not.
    [Fact]
    public async Task PlanAsync_WarnsOfQuantityPricesKeptWithoutAPriceForQuantity1_WhenTheRowNamesNoTiers()
    {
        // Arrange
        var data = CreateData();
        data.AddPrice(Base, "p1", 24);
        data.AddPrice(Base, "p1", 19, quantity: 25);
        data.AddPrice(Base, "p2", 24);
        data.AddPrice(Base, "p2", 19, quantity: 25);
        data.AddPrice(Base, "p3", 30);

        // Act
        var plans = await CreatePart(data).PlanAsync(CreateContext(data),
        [
            CreateRow(1, "p1", "X-1", """{ "list": null }"""),
            CreateRow(2, "p2", "X-2", """{ "list": null, "tiers": [] }"""),
            CreateRow(3, "p3", "X-3", """{ "list": null }"""),
        ]);

        // Assert
        Assert.All(plans, x => Assert.Empty(x.Errors));
        Assert.Contains("SKU 'X-1' has quantity prices in USD but no price for quantity 1, the storefront's base price.", plans[0].Warnings);
        Assert.DoesNotContain(plans[1].Warnings, x => x.Contains("no price for quantity 1", StringComparison.Ordinal));
        Assert.DoesNotContain(plans[2].Warnings, x => x.Contains("no price for quantity 1", StringComparison.Ordinal));
    }

    // The check as the storefront prices a product for a customer of no customer group.
    [Fact]
    public async Task CheckAsync_FindsWhatKeepsAProductFromBeingBoughtForItsPrice()
    {
        // Arrange
        var data = CreateData();
        data.AddPricelist(BaseEur, "EUR", "Base EUR");
        data.Assign(BaseEur, catalogId: CatalogX);
        // The base price is the one for quantity 1: a quantity price's sale of 0 is no finding, and quantity prices alone are
        // no price.
        data.AddPrice(Base, "ok", 9, sale: 0, quantity: 10);
        data.AddPrice(Base, "ok", 10);
        data.AddPrice(BaseEur, "ok", 9);
        data.AddPrice(Base, "tiers", 9, quantity: 10);
        data.AddPrice(BaseEur, "tiers", 9);
        data.AddPrice(Base, "zero", 0);
        data.AddPrice(BaseEur, "zero", 9);
        data.AddPrice(Base, "sale", 10, sale: 0);
        data.AddPrice(BaseEur, "sale", 9);
        data.AddPrice(Base, "no-eur", 10);
        data.AddPrice(Base, "unindexed", 10);
        data.AddPrice(BaseEur, "unindexed", 9);
        var context = CreateContext(data, StoreX, Product("ok"), Product("tiers"), Product("none"), Product("zero"), Product("sale"), Product("no-eur"),
            Product("unindexed"));
        context.Index = new Dictionary<string, ProductIndexState>
        {
            ["ok"] = new() { IsIndexed = true, PriceCurrencies = ["USD", "EUR"] },
            ["unindexed"] = new() { IsIndexed = true, PriceCurrencies = ["EUR"] },
            // Without a price, or not in the index: the price part names no index finding.
            ["zero"] = new() { IsIndexed = true },
            ["no-eur"] = new() { IsIndexed = false },
        };

        // Act
        var findings = await CreatePart(data).CheckAsync(context);

        // Assert
        var byProduct = findings.GroupBy(x => x.ObjectId).ToDictionary(x => x.Key, x => x.Select(f => $"{f.Id} {f.Severity}").ToList());
        Assert.False(byProduct.ContainsKey("ok"));
        Assert.Equal(["price-missing critical"], byProduct["tiers"]);
        Assert.Equal("No price list the store's customers get in USD holds a price of it for quantity 1.", findings.Single(x => x.ObjectId == "tiers").Evidence);
        Assert.Equal(["price-missing critical", "price-missing-in-currency warning"], byProduct["none"]);
        Assert.Equal(["price-missing critical"], byProduct["zero"]);
        Assert.Equal(["price-sale-zero critical"], byProduct["sale"]);
        Assert.Equal(["price-missing-in-currency warning"], byProduct["no-eur"]);
        Assert.Equal(["price-not-in-index warning"], byProduct["unindexed"]);
        Assert.Equal("Its list price in USD is 0.00.", findings.Single(x => x.ObjectId == "zero").Evidence);
        Assert.Equal("No list price above 0 in EUR.", findings.Single(x => x.ObjectId == "no-eur").Evidence);
        Assert.All(findings, x => Assert.Equal(PriceProductSetupPart.PartName, x.Category));
        // As X-Catalog asks: the store, its catalog, each store currency, now.
        Assert.Equal(["USD", "EUR"], data.EvaluationContexts.Select(x => x.Currency));
        Assert.All(data.EvaluationContexts, x => Assert.Equal((StoreX, CatalogX, true), (x.StoreId, x.CatalogId, x.CertainDate > DateTime.UtcNow.AddMinutes(-1))));
    }

    private static PricingSetupTestData CreateData(int basePriority = 0)
    {
        var data = new PricingSetupTestData();
        data.AddPricelist(Base, "USD", "Base USD");
        data.Assign(Base, catalogId: CatalogX, priority: basePriority);

        return data;
    }

    // 'Clearance USD', assigned to the store X only, without conditions and with priority 0: a lower list than 'Base USD' when
    // the base list's priority is above 0.
    private static void AddClearance(PricingSetupTestData data)
    {
        data.AddPricelist(Clearance, "USD", "Clearance USD");
        data.Assign(Clearance, storeId: StoreX);
    }

    private static CatalogProduct Product(string id)
    {
        return new CatalogProduct { Id = id, Code = id.ToUpperInvariant(), Name = $"Product {id}", CatalogId = CatalogX };
    }

    private static List<string> Changes(McpSetupPartPlan plan)
    {
        return plan.Changes.Select(x => $"{x.Field}: {Format(x.From)} -> {Format(x.To)}").ToList();
    }

    private static string Format(object value)
    {
        return value is decimal number ? number.ToString(CultureInfo.InvariantCulture) : value?.ToString() ?? string.Empty;
    }
}
