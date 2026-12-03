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

// Pricing's part of a store's setup, "pricing", a check only: in each store currency, whether a price list without
// conditions reaches the store (StorePricelists), so every customer gets a price, and whether any such list holds a price.
// Critical in the default currency, a warning in another. Pricing registers it with AddStoreSetupPart, with or without the
// MCP module; its findings show to users with pricing:read granted globally.
public class PricingStoreSetupPart(StorePricelists storePricelists, IPriceSearchService priceSearchService, IStoreSetupFindings setupFindings)
    : IStoreSetupCheck
{
    public const string PartName = "pricing";

    public static class FindingIds
    {
        public const string NoPriceList = "pricing-no-price-list";
        public const string PriceListEmpty = "pricing-price-list-empty";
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

    // Each store currency, or the one the readiness report is asked for. The storefront takes a product's price from the list
    // of the highest priority that holds one (DefaultPricingPriorityFilterPolicy), so an empty base price list is a finding
    // only when no other price list without conditions holds a price either; the finding names the base one.
    public virtual async Task<IList<McpFinding>> CheckAsync(StoreSetupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var store = context.Store;
        var findings = new List<McpFinding>();
        var now = DateTime.UtcNow;

        foreach (var currency in GetCurrencies(context))
        {
            var severity = currency.EqualsIgnoreCase(store.DefaultCurrency) ? McpFindingSeverities.Critical : McpFindingSeverities.Warning;
            var assignments = await storePricelists.GetAssignmentsAsync(store, currency, now);
            var assignment = storePricelists.GetBaseAssignment(assignments);

            if (assignment == null)
            {
                findings.Add(CreateNoPriceListFinding(store, currency, severity));
            }
            else if (!await HasPricesAsync(assignments))
            {
                findings.Add(CreateEmptyFinding(store, assignment.Pricelist?.Name ?? assignment.PricelistId, currency, severity));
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

    // Whether a price list every customer gets from the assignments (no conditions, priority 0 or more) holds a price.
    protected virtual async Task<bool> HasPricesAsync(IList<PricelistAssignment> assignments)
    {
        var pricelistIds = assignments
            .Where(x => storePricelists.HasAcceptablePriority(x) && !storePricelists.HasConditions(x))
            .Select(x => x.PricelistId)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var pricelistId in pricelistIds)
        {
            if (await HasPricesAsync(pricelistId))
            {
                return true;
            }
        }

        return false;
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
        finding.Evidence = $"No price list in {currency} is assigned to the store or to its catalog without conditions, with dates covering " +
            "today and a priority of 0 or more.";
        finding.Fix = $"Create a price list in {currency} and assign it to the store or to its catalog without conditions: Pricing > " +
            "Price lists in the back office. Products saved with a price in this currency get one too.";

        return finding;
    }

    protected virtual McpFinding CreateEmptyFinding(Store store, string pricelistName, string currency, string severity)
    {
        var finding = CreateFinding(store, FindingIds.PriceListEmpty, currency, severity);
        finding.Title = $"The store's price list in {currency} holds no price";
        finding.Evidence = $"The price list '{pricelistName}', which every customer of the store gets in {currency}, holds no price.";
        finding.Fix = $"Add prices to the price list '{pricelistName}': with the products' prices, or in the back office, Pricing > Price lists.";

        return finding;
    }

    // A finding of the part in a currency whose customers see no prices; fixed in Pricing, not on the store's screen.
    protected virtual McpFinding CreateFinding(Store store, string id, string currency, string severity)
    {
        var finding = setupFindings.ForStore(store, PartName, id, severity);
        finding.Why = $"Customers who shop in {currency} see no prices and cannot buy.";
        finding.Screen = null;

        return finding;
    }
}
