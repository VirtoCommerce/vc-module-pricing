using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CoreModule.Core.Conditions;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.PricingModule.Core.Model;
using VirtoCommerce.PricingModule.Core.Model.Search;
using VirtoCommerce.PricingModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Model.Search;
using VirtoCommerce.StoreModule.Core.Services;

namespace VirtoCommerce.PricingModule.Data.MCP;

// The price lists of a store in a currency, as the storefront chooses them (PricingEvaluatorService): an assignment counts
// when it names the store or the store's catalog (a virtual store: the virtual catalog), its price list is in the currency
// and its dates cover the moment. The base one is the first assignment without conditions and with a priority of 0 or
// more, in the evaluator's order (priority, then name, descending): its prices are what every customer of the store gets,
// unless a list of a higher priority with conditions has its own price for some of them; a product it holds no price for
// gets the price of the next list that reaches the store. Prices of a product's row and the store's readiness rule both
// use it, so they name the same price list.
public class StorePricelists(IPricelistAssignmentSearchService assignmentSearchService, IStoreSearchService storeSearchService)
{
    // Every assignment that reaches the store in the currency at the moment, in the evaluator's order.
    public virtual async Task<IList<PricelistAssignment>> GetAssignmentsAsync(Store store, string currency, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(store);

        var assignments = new List<PricelistAssignment>();
        assignments.AddRange(await SearchAsync(storeId: store.Id));

        if (!string.IsNullOrEmpty(store.Catalog))
        {
            assignments.AddRange(await SearchAsync(catalogId: store.Catalog));
        }

        return assignments
            .DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Where(x => string.Equals(x.Pricelist?.Currency, currency, StringComparison.Ordinal) && IsWithinDates(x, now))
            .OrderByDescending(x => x.Priority)
            .ThenByDescending(x => x.Name)
            .ToList();
    }

    // The base assignment, with its price list; null when no assignment without conditions reaches the store in the currency.
    public virtual async Task<PricelistAssignment> GetBaseAssignmentAsync(Store store, string currency, DateTime now)
    {
        return GetBaseAssignment(await GetAssignmentsAsync(store, currency, now));
    }

    // The first assignment without conditions and with a priority of 0 or more, of assignments in the evaluator's order.
    public virtual PricelistAssignment GetBaseAssignment(IEnumerable<PricelistAssignment> assignments)
    {
        return assignments.FirstOrDefault(x => HasAcceptablePriority(x) && !HasConditions(x));
    }

    // The storefront takes no price from an assignment of a priority below 0 (DefaultPricingPriorityFilterPolicy).
    public virtual bool HasAcceptablePriority(PricelistAssignment assignment)
    {
        return assignment.Priority >= 0;
    }

    // An assignment saved without conditions loads with an empty tree, which the evaluator counts as met by every customer.
    public virtual bool HasConditions(PricelistAssignment assignment)
    {
        return HasConditions(assignment?.DynamicExpression);
    }

    // How many stores an assignment of the price list reaches: the stores it is assigned to, and the stores whose catalog it
    // is assigned to. Every store counts, whoever reads the answer: the price reaches them all.
    public virtual async Task<int> CountStoresAsync(string pricelistId)
    {
        var criteria = AbstractTypeFactory<PricelistAssignmentsSearchCriteria>.TryCreateInstance();
        criteria.PriceListIds = [pricelistId];
        var assignments = await assignmentSearchService.SearchAllNoCloneAsync(criteria);
        var storeIds = assignments.Where(x => !string.IsNullOrEmpty(x.StoreId)).Select(x => x.StoreId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var catalogIds = assignments.Where(x => !string.IsNullOrEmpty(x.CatalogId)).Select(x => x.CatalogId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (catalogIds.Count > 0)
        {
            var stores = await storeSearchService.SearchAllNoCloneAsync(AbstractTypeFactory<StoreSearchCriteria>.TryCreateInstance());
            storeIds.UnionWith(stores.Where(x => !string.IsNullOrEmpty(x.Catalog) && catalogIds.Contains(x.Catalog)).Select(x => x.Id));
        }

        return storeIds.Count;
    }

    // The store's currencies, the default one first, each once.
    public virtual IList<string> GetCurrencies(Store store)
    {
        return new[] { store.DefaultCurrency }
            .Concat(store.Currencies ?? [])
            .Where(x => !string.IsNullOrEmpty(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // A condition tree holds conditions when a node below it is not a block: the blocks only group the conditions.
    protected virtual bool HasConditions(IConditionTree tree)
    {
        return tree?.Children?.Any(x => x is not BlockConditionAndOr || HasConditions(x)) == true;
    }

    protected virtual bool IsWithinDates(PricelistAssignment assignment, DateTime now)
    {
        return (assignment.StartDate == null || now >= assignment.StartDate) && (assignment.EndDate == null || assignment.EndDate >= now);
    }

    protected virtual async Task<IList<PricelistAssignment>> SearchAsync(string storeId = null, string catalogId = null)
    {
        var criteria = AbstractTypeFactory<PricelistAssignmentsSearchCriteria>.TryCreateInstance();
        criteria.StoreIds = storeId == null ? null : [storeId];
        criteria.CatalogIds = catalogId == null ? null : [catalogId];

        return await assignmentSearchService.SearchAllNoCloneAsync(criteria);
    }
}
