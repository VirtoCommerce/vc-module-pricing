using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.PricingModule.Core.Model;
using VirtoCommerce.PricingModule.Core.Model.Search;
using VirtoCommerce.PricingModule.Core.Services;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using VirtoCommerce.StoreModule.Core.Model;
using PricingPermissions = VirtoCommerce.PricingModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.PricingModule.Data.MCP.StoreSetup;

// Pricing's part of a store's setup, "pricing", a check only: in each store currency, whether a price list reaches the
// store (StorePricelists), whether one that reaches it holds a price, and whether one without conditions, which every
// customer gets, does. Without a price nobody can buy: critical in the default currency, a warning in another. Prices only
// in lists with conditions, as in a store priced by customer group lists, are a warning in every currency: the customers
// who meet the conditions can buy, so the store can open. Pricing registers it with AddStoreSetupPart, with or without the
// MCP module; its findings show to users with pricing:read granted globally.
public class PricingStoreSetupPart(StorePricelists storePricelists, IPriceSearchService priceSearchService, IStoreSetupFindings setupFindings)
    : IStoreSetupCheck
{
    public const string PartName = "pricing";

    public static class FindingIds
    {
        public const string NoPriceList = "pricing-no-price-list";
        public const string PriceListEmpty = "pricing-price-list-empty";
        public const string ConditionsOnly = "pricing-conditions-only";
    }

    public virtual string Name => PartName;

    public virtual string Title => "Pricing";

    // Pricing's permissions cannot be limited to stores.
    public virtual McpSetupPermissions Permissions
    {
        get
        {
            var permissions = AbstractTypeFactory<McpSetupPermissions>.TryCreateInstance();
            permissions.Read = PricingPermissions.Read;

            return permissions;
        }
    }

    // Each store currency, or the one the readiness report is asked for, with at most one finding (CheckCurrencyAsync).
    public virtual async Task<IList<McpFinding>> CheckAsync(StoreSetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var findings = new List<McpFinding>();
        var now = DateTime.UtcNow;

        foreach (var currency in GetCurrencies(context))
        {
            var finding = await CheckCurrencyAsync(context.Store, currency, now);

            if (finding != null)
            {
                findings.Add(finding);
            }
        }

        return findings;
    }

    protected virtual IList<string> GetCurrencies(StoreSetupContext context)
    {
        var currencies = storePricelists.GetCurrencies(context.Store);

        if (string.IsNullOrEmpty(context.Currency))
        {
            return currencies;
        }

        return currencies.Where(x => x.EqualsIgnoreCase(context.Currency)).ToList();
    }

    // The first rule the currency fails gives its finding: a price list reaches the store with a priority of 0 or more, with
    // or without conditions; one that reaches it holds a price, else nobody can buy; one without conditions does, else only
    // the customers who meet a list's conditions can. The storefront takes a product's price from the list of the highest
    // priority that holds one (DefaultPricingPriorityFilterPolicy), so an empty price list is no finding while another one
    // holds prices.
    protected virtual async Task<McpFinding> CheckCurrencyAsync(Store store, string currency, DateTime now)
    {
        var severity = currency.EqualsIgnoreCase(store.DefaultCurrency) ? McpFindingSeverities.Critical : McpFindingSeverities.Warning;
        var assignments = (await storePricelists.GetAssignmentsAsync(store, currency, now)).Where(storePricelists.HasAcceptablePriority).ToList();

        if (assignments.Count == 0)
        {
            return CreateNoPriceListFinding(store, currency, severity);
        }

        var priced = await GetPricedAssignmentAsync(assignments);

        if (priced == null)
        {
            return CreateEmptyFinding(store, assignments, currency, severity);
        }

        return storePricelists.HasConditions(priced) ? CreateConditionsOnlyFinding(store, assignments, currency) : null;
    }

    // The first assignment whose price list holds a price, those without conditions first, each group in the evaluator's
    // order, so a store whose customers all get prices counts no list with conditions; null when no list holds one. Each
    // list is counted once, and the counting stops at the first list with prices.
    protected virtual async Task<PricelistAssignment> GetPricedAssignmentAsync(IList<PricelistAssignment> assignments)
    {
        var candidates = assignments
            .OrderBy(x => storePricelists.HasConditions(x))
            .DistinctBy(x => x.PricelistId, StringComparer.OrdinalIgnoreCase);

        foreach (var assignment in candidates)
        {
            if (await HasPricesAsync(assignment.PricelistId))
            {
                return assignment;
            }
        }

        return null;
    }

    protected virtual async Task<bool> HasPricesAsync(string pricelistId)
    {
        var criteria = AbstractTypeFactory<PricesSearchCriteria>.TryCreateInstance();
        criteria.PriceListIds = [pricelistId];
        // Counted only: with Take 0 the search loads no price.
        criteria.Take = 0;

        return (await priceSearchService.SearchAsync(criteria)).TotalCount > 0;
    }

    protected virtual McpFinding CreateNoPriceListFinding(Store store, string currency, string severity)
    {
        var finding = CreateFinding(store, FindingIds.NoPriceList, currency, severity);
        finding.Title = $"No price list reaches the store in {currency}";
        finding.Evidence = $"No price list in {currency} is assigned to the store or to its catalog with dates covering today and a " +
            "priority of 0 or more.";
        finding.Fix = $"Create a price list in {currency} and assign it to the store or to its catalog, without conditions so that every " +
            "customer gets its prices: Pricing > Price lists in the back office. Products saved with a price in this currency get one too.";

        return finding;
    }

    // No price list that reaches the store holds a price, so nobody can buy; the list is named when it is the only one.
    protected virtual McpFinding CreateEmptyFinding(Store store, IList<PricelistAssignment> assignments, string currency, string severity)
    {
        var finding = CreateFinding(store, FindingIds.PriceListEmpty, currency, severity);
        var pricelists = assignments.DistinctBy(x => x.PricelistId, StringComparer.OrdinalIgnoreCase).ToList();

        if (pricelists.Count == 1)
        {
            var pricelistName = pricelists[0].Pricelist?.Name ?? pricelists[0].PricelistId;
            finding.Title = $"The store's price list in {currency} holds no price";
            finding.Evidence = $"The price list '{pricelistName}', the only one that reaches the store in {currency}, holds no price.";
            finding.Fix = $"Add prices to the price list '{pricelistName}': with the products' prices, or in the back office, Pricing > Price lists.";
        }
        else
        {
            finding.Title = $"The store's price lists in {currency} hold no price";
            finding.Evidence = $"The price lists that reach the store in {currency} hold no price.";
            finding.Fix = $"Add prices to a price list that reaches the store in {currency}: with the products' prices, or in the back office, " +
                "Pricing > Price lists.";
        }

        return finding;
    }

    // Prices only in price lists with conditions, whether no list without conditions reaches the store or the ones that do
    // are empty: a warning in every currency, as the customers who meet the conditions can buy.
    protected virtual McpFinding CreateConditionsOnlyFinding(Store store, IList<PricelistAssignment> assignments, string currency)
    {
        var finding = CreateFinding(store, FindingIds.ConditionsOnly, currency, McpFindingSeverities.Warning);
        finding.Title = $"Only price lists with conditions hold prices in {currency}";
        finding.Why = $"Only customers who meet a price list's conditions get prices in {currency}; the others, guests included, see no " +
            "price, and the cart refuses the product.";

        if (assignments.All(x => storePricelists.HasConditions(x)))
        {
            finding.Evidence = $"Every price list that reaches the store in {currency} has conditions.";
            finding.Fix = $"To sell to every customer, assign a price list in {currency} without conditions to the store or to its catalog: " +
                "Pricing > Price lists in the back office.";
        }
        else
        {
            finding.Evidence = $"No price list without conditions that reaches the store in {currency} holds a price, but one with conditions does.";
            finding.Fix = $"To sell to every customer, add prices to a price list without conditions that reaches the store in {currency}: " +
                "Pricing > Price lists in the back office.";
        }

        return finding;
    }

    // A finding of the part in a currency in which customers see no prices, all of them unless the finding's why says which
    // (CreateConditionsOnlyFinding); fixed in Pricing, not on the store's screen.
    protected virtual McpFinding CreateFinding(Store store, string id, string currency, string severity)
    {
        var finding = setupFindings.ForStore(store, PartName, id, severity);
        finding.Why = $"Customers who shop in {currency} see no prices and cannot buy.";
        finding.Screen = null;

        return finding;
    }
}
