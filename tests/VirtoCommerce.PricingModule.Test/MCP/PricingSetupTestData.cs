using System;
using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.CoreModule.Core.Conditions;
using VirtoCommerce.PricingModule.Core.Model;
using VirtoCommerce.PricingModule.Core.Model.Conditions;
using VirtoCommerce.PricingModule.Core.Model.Search;
using VirtoCommerce.StoreModule.Core.Model;

namespace VirtoCommerce.PricingModule.Test.MCP;

// The data of the pricing setup tests: the store X sells the catalog X in USD (its default) and EUR; the store Y sells the
// catalog X too, in USD; the store Z sells another catalog. Each test adds the price lists, assignments and prices it needs.
public class PricingSetupTestData
{
    public const string StoreX = "store-x";
    public const string StoreY = "store-y";
    public const string StoreZ = "store-z";
    public const string CatalogX = "catalog-x";
    public const string CatalogZ = "catalog-z";

    public List<Store> Stores { get; } =
    [
        new() { Id = StoreX, Name = "Store X", Catalog = CatalogX, DefaultCurrency = "USD", Currencies = ["USD", "EUR"] },
        new() { Id = StoreY, Name = "Store Y", Catalog = CatalogX, DefaultCurrency = "USD", Currencies = ["USD"] },
        new() { Id = StoreZ, Name = "Store Z", Catalog = CatalogZ, DefaultCurrency = "USD", Currencies = ["USD"] },
    ];

    public List<Pricelist> Pricelists { get; } = [];

    public List<PricelistAssignment> Assignments { get; } = [];

    public List<Price> Prices { get; } = [];

    // As Pricing's PriceSearchService answers from its cache: the stored price objects themselves, whatever clone asks.
    public bool SearchReturnsStoredPrices { get; set; }

    // Every write the services were asked for, in order: "save prices p1 USD 1", "delete prices price-2".
    public List<string> Writes { get; } = [];

    // The catalog's variations: a variation's main product by the variation's id, for the prices the evaluator inherits.
    public Dictionary<string, string> MainProductIds { get; } = [];

    // The contexts the evaluator was asked with, in order.
    public List<PriceEvaluationContext> EvaluationContexts { get; } = [];

    // The criteria the price search was asked with, in order.
    public List<PricesSearchCriteria> PriceSearches { get; } = [];

    public Store GetStore(string id)
    {
        return Stores.First(x => x.Id == id);
    }

    public Pricelist AddPricelist(string id, string currency, string name = null)
    {
        var pricelist = new Pricelist { Id = id, Name = name ?? id, Currency = currency };
        Pricelists.Add(pricelist);

        return pricelist;
    }

    // An assignment of the price list to a store or a catalog; conditional: for one customer group only.
    public PricelistAssignment Assign(string pricelistId, string storeId = null, string catalogId = null, int priority = 0, bool conditional = false,
        string name = null, DateTime? endDate = null)
    {
        var block = new BlockPricingCondition { Children = [] };
        if (conditional)
        {
            block.Children.Add(new UserGroupsContainsCondition { Group = "VIP" });
        }

        var assignment = new PricelistAssignment
        {
            Id = $"assignment-{Assignments.Count + 1}",
            Name = name ?? $"{pricelistId} to {storeId ?? catalogId}",
            PricelistId = pricelistId,
            StoreId = storeId,
            CatalogId = catalogId,
            Priority = priority,
            EndDate = endDate,
            // An assignment without conditions loads with a tree whose block is empty, as the back office saves it.
            DynamicExpression = new PriceConditionTree { Children = [block] },
        };
        Assignments.Add(assignment);

        return assignment;
    }

    public Price AddPrice(string pricelistId, string productId, decimal list, decimal? sale = null, int quantity = 1, DateTime? startDate = null)
    {
        var pricelist = Pricelists.First(x => x.Id == pricelistId);
        var price = new Price
        {
            Id = $"price-{Prices.Count + 1}",
            PricelistId = pricelistId,
            Currency = pricelist.Currency,
            ProductId = productId,
            List = list,
            Sale = sale,
            MinQuantity = quantity,
            StartDate = startDate,
        };
        Prices.Add(price);

        return price;
    }
}
