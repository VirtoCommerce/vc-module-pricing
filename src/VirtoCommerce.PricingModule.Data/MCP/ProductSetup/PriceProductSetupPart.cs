using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.PricingModule.Core.MCP.ProductSetup;
using VirtoCommerce.PricingModule.Core.Model;
using VirtoCommerce.PricingModule.Core.Model.Search;
using VirtoCommerce.PricingModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Model;
using PricingPermissions = VirtoCommerce.PricingModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.PricingModule.Data.MCP.ProductSetup;

// Pricing's part of a product as a store sells it, "price": per store currency, the product's prices in the price list the
// storefront takes its price from now (GetEffectivePricelistIdsAsync), list and sale for quantity 1 and the prices from
// larger quantities on; a product without a price of its own gets them in the price list every customer of the store gets
// (StorePricelists). Its check mirrors how the storefront prices a product: X-Catalog evaluates the store's price lists for
// the currency now (IPricingEvaluatorService), and the cart refuses a product without a list price above 0 or with a sale
// price of 0. Pricing cannot call those modules, which depend on it, so each rule is a protected virtual method. Pricing
// registers the part with AddProductSetupPart, with or without the MCP module.
public partial class PriceProductSetupPart(
    StorePricelists storePricelists,
    IPricingEvaluatorService pricingEvaluator,
    IPriceSearchService priceSearchService,
    IPriceService priceService,
    IPricelistService pricelistService,
    IPricelistAssignmentService assignmentService,
    AbstractValidator<Price> priceValidator,
    IProductSetupFindings setupFindings)
    : IProductSetupState, IProductSetupCheck, IProductSetupSection
{
    public const string PartName = "price";

    // The prices one search page reads: the criteria's default of 20 would cost a page of queries per 20 prices.
    private const int SearchPageSize = 1000;

    // The longest name a price list and an assignment take: the columns PricelistEntity.Name and PricelistAssignmentEntity.Name.
    private const int MaxNameLength = 128;

    public static class FindingIds
    {
        public const string Missing = "price-missing";
        public const string SaleZero = "price-sale-zero";
        public const string MissingInCurrency = "price-missing-in-currency";
        public const string NotInIndex = "price-not-in-index";
    }

    public virtual string Name => PartName;

    public virtual string Title => "Price";

    // Pricing's permissions cannot be limited, so they count only when granted globally. A row that creates a product
    // changes prices like any other: pricing:update; a plan that creates a price list names pricing:create too.
    public virtual McpSetupPermissions Permissions
    {
        get
        {
            var permissions = AbstractTypeFactory<McpSetupPermissions>.TryCreateInstance();
            permissions.Read = PricingPermissions.Read;
            permissions.Update = PricingPermissions.Update;
            permissions.Create = PricingPermissions.Update;

            return permissions;
        }
    }

    public virtual Type SectionType => typeof(PriceProductSection);

    // Each product's prices in the store, in the section's shape: per store currency, the prices without dates of the price
    // list the storefront takes the product's price from (GetEffectivePricelistIdsAsync), which the entry names. A currency
    // in which the product has no price of its own is left out. Sent back in a row, they change nothing.
    public virtual async Task<IDictionary<string, object>> GetStatesAsync(ProductSetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var productIds = context.Products.Select(x => x.Id).Where(x => !string.IsNullOrEmpty(x)).ToList();

        if (productIds.Count == 0)
        {
            return result;
        }

        var now = DateTime.UtcNow;
        var effective = new List<(string Currency, IDictionary<string, string> PricelistIds)>();

        foreach (var currency in GetStoreCurrencies(context.Store))
        {
            effective.Add((currency, await GetEffectivePricelistIdsAsync(context.Store, currency, productIds, now)));
        }

        var pricelistIds = effective.SelectMany(x => x.PricelistIds.Values).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var prices = await GetUndatedPricesAsync(pricelistIds, productIds, clone: false);

        foreach (var productId in productIds)
        {
            var section = AbstractTypeFactory<PriceProductSection>.TryCreateInstance();

            foreach (var (currency, productPricelistIds) in effective)
            {
                if (!productPricelistIds.TryGetValue(productId, out var pricelistId))
                {
                    continue;
                }

                var productPrices = prices.Where(x => x.ProductId.EqualsIgnoreCase(productId) && x.PricelistId.EqualsIgnoreCase(pricelistId)).ToList();
                if (productPrices.Count > 0)
                {
                    section.Prices.Add(CreateStateEntry(currency, pricelistId, productPrices));
                }
            }

            if (section.Prices.Count > 0)
            {
                result[productId] = section;
            }
        }

        return result;
    }

    // What keeps each product from being bought for its price, as the storefront prices it for a customer of no customer
    // group: the price lists of the store and its catalog in each store currency, now.
    public virtual async Task<IList<McpFinding>> CheckAsync(ProductSetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var findings = new List<McpFinding>();
        var currencies = GetStoreCurrencies(context.Store);

        if (context.Products.Count == 0 || currencies.Count == 0)
        {
            return findings;
        }

        var now = DateTime.UtcNow;
        var productIds = context.Products.Select(x => x.Id).ToList();
        var basePrices = new Dictionary<string, IDictionary<string, Price>>(StringComparer.OrdinalIgnoreCase);

        foreach (var currency in currencies)
        {
            basePrices[currency] = await EvaluateBasePricesAsync(context.Store, currency, productIds, now);
        }

        var defaultCurrency = currencies[0];

        foreach (var product in context.Products)
        {
            var price = basePrices[defaultCurrency].TryGetValue(product.Id, out var found) ? found : null;
            var productFindings = new[]
            {
                CheckPrice(product, defaultCurrency, price),
                CheckSale(product, defaultCurrency, price),
                CheckOtherCurrencies(product, currencies.Skip(1).Where(x => !HasListPrice(basePrices[x], product.Id)).ToList()),
                CheckIndex(context, product, defaultCurrency, price),
            };

            findings.AddRange(productFindings.Where(x => x != null));
        }

        return findings;
    }

    // No list price above 0 in the store's default currency: the storefront shows no price and the cart refuses it.
    protected virtual McpFinding CheckPrice(CatalogProduct product, string currency, Price price)
    {
        if (price?.List > 0)
        {
            return null;
        }

        var finding = CreateFinding(product, FindingIds.Missing, McpFindingSeverities.Critical);
        finding.Title = $"The product has no price in {currency}";
        finding.Why = "The storefront shows no price for it, and the cart refuses a product without a list price above 0.";
        finding.Evidence = price == null
            ? $"No price list the store's customers get in {currency} holds a price of it for quantity 1."
            : $"Its list price in {currency} is {Format(price.List)}.";
        finding.Fix = $"Give the product a list price above 0 in {currency}, in the store's price list.";

        return finding;
    }

    // A sale price of 0: the cart refuses a product whose price to pay is 0.
    protected virtual McpFinding CheckSale(CatalogProduct product, string currency, Price price)
    {
        if (price == null || price.List <= 0 || price.Sale != 0)
        {
            return null;
        }

        var finding = CreateFinding(product, FindingIds.SaleZero, McpFindingSeverities.Critical);
        finding.Title = $"The product's sale price in {currency} is 0";
        finding.Why = "The cart refuses a product whose price to pay is 0.";
        finding.Evidence = $"List price {Format(price.List)}, sale price 0, in {currency}.";
        finding.Fix = "Remove the sale price, or set one above 0.";

        return finding;
    }

    // Store currencies other than the default one without a list price: customers who shop in them cannot buy it.
    protected virtual McpFinding CheckOtherCurrencies(CatalogProduct product, IList<string> currencies)
    {
        if (currencies.Count == 0)
        {
            return null;
        }

        var finding = CreateFinding(product, FindingIds.MissingInCurrency, McpFindingSeverities.Warning);
        finding.Title = "The product has no price in some of the store's currencies";
        finding.Why = "Customers who shop in these currencies cannot buy it.";
        finding.Evidence = $"No list price above 0 in {string.Join(", ", currencies)}.";
        finding.Fix = "Give the product a list price in each of these currencies, in the store's price lists.";

        return finding;
    }

    // The search index holds no price of a priced product in the default currency: the theme leaves it out of listings
    // until the index updates. A product missing from the index is the product part's finding.
    protected virtual McpFinding CheckIndex(ProductSetupContext context, CatalogProduct product, string currency, Price price)
    {
        if (!(price?.List > 0) || !IsIndexedWithoutPrice(context, product, currency))
        {
            return null;
        }

        var finding = CreateFinding(product, FindingIds.NotInIndex, McpFindingSeverities.Warning);
        finding.Title = $"The search index holds no price of the product in {currency}";
        finding.Why = "The storefront leaves a product without an indexed price out of its listings until the index updates.";
        finding.Evidence = $"The product's document in the search index has no price in {currency}.";
        finding.Fix = "Wait for the search index to update, or rebuild the product index on the Search index screen.";

        return finding;
    }

    // Whether the product's document in the search index holds no price in the currency: false for a product the context has
    // no index state of, or one not in the index.
    protected virtual bool IsIndexedWithoutPrice(ProductSetupContext context, CatalogProduct product, string currency)
    {
        return context.Index != null && context.Index.TryGetValue(product.Id, out var state) && state.IsIndexed && !state.PriceCurrencies.ContainsIgnoreCase(currency);
    }

    // Each product's price for quantity 1 in the currency, as the storefront evaluates it for a customer of no customer
    // group: from the store's and its catalog's price lists now, the one of the highest priority that holds a price, of
    // lists of the same priority the cheaper price.
    protected virtual async Task<IDictionary<string, Price>> EvaluateBasePricesAsync(Store store, string currency, IList<string> productIds, DateTime now)
    {
        var context = AbstractTypeFactory<PriceEvaluationContext>.TryCreateInstance();
        context.StoreId = store.Id;
        context.CatalogId = store.Catalog;
        context.ProductIds = productIds;
        context.Currency = currency;
        context.CertainDate = now;

        var prices = await pricingEvaluator.EvaluateProductPricesAsync(context);

        return prices
            .Where(x => x.MinQuantity <= 1)
            .DistinctBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.ProductId, StringComparer.OrdinalIgnoreCase);
    }

    // The price list the storefront takes each product's price from in the currency now: the list of its price for quantity
    // 1 (EvaluateBasePricesAsync), by product id. Only a price of the product's own counts: the evaluator gives a variation
    // without prices its main product's, without an id, and the main product's list is not the variation's. A product
    // without a price of its own is left out.
    protected virtual async Task<IDictionary<string, string>> GetEffectivePricelistIdsAsync(Store store, string currency, IList<string> productIds, DateTime now)
    {
        var prices = await EvaluateBasePricesAsync(store, currency, productIds, now);

        return prices.Values
            .Where(x => !string.IsNullOrEmpty(x.Id))
            .ToDictionary(x => x.ProductId, x => x.PricelistId, StringComparer.OrdinalIgnoreCase);
    }

    protected virtual bool HasListPrice(IDictionary<string, Price> prices, string productId)
    {
        return prices.TryGetValue(productId, out var price) && price.List > 0;
    }

    // The store's default currency first, then its other currencies.
    protected virtual IList<string> GetStoreCurrencies(Store store)
    {
        return storePricelists.GetCurrencies(store);
    }

    // The prices of the products in the price lists, without dates: dated prices are left as they are.
    protected virtual async Task<IList<Price>> GetUndatedPricesAsync(IList<string> pricelistIds, IList<string> productIds, bool clone)
    {
        if (pricelistIds.Count == 0 || productIds.Count == 0)
        {
            return [];
        }

        var criteria = AbstractTypeFactory<PricesSearchCriteria>.TryCreateInstance();
        criteria.PriceListIds = pricelistIds;
        criteria.ProductIds = productIds;
        criteria.Take = SearchPageSize;

        var prices = await priceSearchService.SearchAllAsync(criteria, clone);

        // PriceSearchService keeps a search's whole result in its cache and answers a repeated search with the same price
        // objects, whatever clone asks. A plan changes the prices it gets, so with clone it gets copies: otherwise the dry run
        // would leave its planned values in the cache, and the approved run would find nothing to change.
        return prices.Where(x => x.StartDate == null && x.EndDate == null).Select(x => clone ? x.CloneTyped() : x).ToList();
    }

    protected virtual PriceSectionEntry CreateStateEntry(string currency, string pricelistId, IList<Price> prices)
    {
        var entry = AbstractTypeFactory<PriceSectionEntry>.TryCreateInstance();
        entry.Currency = currency;
        entry.PriceListId = pricelistId;

        var basePrice = prices.FirstOrDefault(x => x.MinQuantity <= 1);
        if (basePrice != null)
        {
            entry.List = basePrice.List;
            entry.Sale = basePrice.Sale;
        }

        var tiers = prices
            .Where(x => x.MinQuantity > 1)
            .DistinctBy(x => x.MinQuantity)
            .OrderBy(x => x.MinQuantity)
            .Select(CreateTier)
            .ToList();

        if (tiers.Count > 0)
        {
            entry.Tiers = tiers;
        }

        return entry;
    }

    protected virtual PriceSectionTier CreateTier(Price price)
    {
        var tier = AbstractTypeFactory<PriceSectionTier>.TryCreateInstance();
        tier.Quantity = price.MinQuantity;
        tier.List = price.List;
        tier.Sale = price.Sale;

        return tier;
    }

    protected virtual McpFinding CreateFinding(CatalogProduct product, string id, string severity)
    {
        return setupFindings.ForProduct(product, Name, id, severity);
    }

    protected virtual string Format(decimal value)
    {
        return value.ToString("0.00##", CultureInfo.InvariantCulture);
    }
}
