using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.PricingModule.Core.MCP.ProductSetup;
using VirtoCommerce.PricingModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Model;
using PricingPermissions = VirtoCommerce.PricingModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.PricingModule.Data.MCP.ProductSetup;

// Prices are matched by quantity and updated in place, so a row sent again changes nothing and no quantity gets a
// second price. Dated prices are left as they are.
public partial class PriceProductSetupPart
{
    public virtual async Task<IList<McpSetupPartPlan>> PlanAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rows);

        var now = DateTime.UtcNow;
        var plans = rows.Select(_ => AbstractTypeFactory<PricePartPlan>.TryCreateInstance()).ToList();
        var read = new List<(int Row, PriceSectionEntry Entry, string Currency)>();

        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].GetSection(Name) is not PriceProductSection section)
            {
                continue;
            }

            var rowEntries = ReadEntries(context.Store, section, plans[i]);

            if (plans[i].Errors.Count > 0)
            {
                continue;
            }

            foreach (var (entry, currency) in rowEntries)
            {
                read.Add((i, entry, currency));
            }
        }

        var entries = await GetTargetsAsync(context.Store, rows, read, now);

        // The current prices of the whole call, with those of the targets' lists of the same priority, in one search.
        var pricelistIds = entries
            .Where(x => x.Target.Error == null && !x.Target.IsNew)
            .SelectMany(x => x.Target.SamePriorityPricelists.Select(p => p.Id).Prepend(x.Target.Pricelist.Id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var productIds = entries.Where(x => !rows[x.Row].IsNewProduct).Select(x => rows[x.Row].Product.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var prices = await GetUndatedPricesAsync(pricelistIds, productIds, clone: true);

        foreach (var (row, entry, currency, target) in entries)
        {
            PlanEntry(rows[row], plans[row], entry, currency, target, prices);
        }

        return [.. plans];
    }

    // The rows were planned on the data of the moment, right before (ProductSetupService).
    public virtual async Task ApplyAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var plans = rows.Select(x => x.Plans.TryGetValue(Name, out var plan) ? plan : null).OfType<PricePartPlan>().ToList();
        var pricelists = plans.SelectMany(x => x.NewPricelists).DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var assignments = plans.SelectMany(x => x.NewAssignments).DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var saved = plans.SelectMany(x => x.SavedPrices).ToList();
        var deleted = plans.SelectMany(x => x.DeletedPrices).Select(x => x.Id).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (pricelists.Count > 0)
        {
            await pricelistService.SaveChangesAsync(pricelists);
        }

        if (assignments.Count > 0)
        {
            await assignmentService.SaveChangesAsync(assignments);
        }

        if (saved.Count > 0)
        {
            await priceService.SaveChangesAsync(saved);
        }

        if (deleted.Count > 0)
        {
            await priceService.DeleteAsync(deleted);
        }
    }

    protected virtual IList<(PriceSectionEntry Entry, string Currency)> ReadEntries(Store store, PriceProductSection section, PricePartPlan plan)
    {
        var result = new List<(PriceSectionEntry Entry, string Currency)>();
        var storeCurrencies = GetStoreCurrencies(store);

        foreach (var entry in section.Prices ?? [])
        {
            if (entry == null)
            {
                plan.Errors.Add("A price is an object: { \"list\": ..., \"sale\": ..., \"tiers\": [ { \"quantity\": ..., \"list\": ... } ] }.");
                continue;
            }

            var named = entry.Currency.WhiteSpaceToNull()?.Trim();
            var currency = named == null ? storeCurrencies.FirstOrDefault() : storeCurrencies.FirstOrDefault(x => x.EqualsIgnoreCase(named));

            if (currency == null)
            {
                plan.Errors.Add(named == null
                    ? $"Store '{store.Id}' has no currency: a price needs one."
                    : $"Store '{store.Id}' does not sell in {named}: its currencies are {string.Join(", ", storeCurrencies)}.");
                continue;
            }

            if (result.Any(x => x.Currency.EqualsIgnoreCase(currency)))
            {
                plan.Errors.Add($"Two prices in {currency}: a row has one price per currency.");
                continue;
            }

            result.Add((entry, currency));
        }

        return result;
    }

    protected virtual async Task<IList<(int Row, PriceSectionEntry Entry, string Currency, PriceTarget Target)>> GetTargetsAsync(Store store,
        IList<ProductSetupRow> rows, IList<(int Row, PriceSectionEntry Entry, string Currency)> entries, DateTime now)
    {
        var unnamed = entries.Where(x => string.IsNullOrWhiteSpace(x.Entry.PriceListId) && !rows[x.Row].IsNewProduct).ToList();
        var effective = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var currency in unnamed.Select(x => x.Currency).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var productIds = unnamed.Where(x => x.Currency.EqualsIgnoreCase(currency)).Select(x => rows[x.Row].Product.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            foreach (var (productId, pricelistId) in await GetEffectivePricelistIdsAsync(store, currency, productIds, now))
            {
                effective[$"{currency}|{productId}"] = pricelistId;
            }
        }

        var targets = new Dictionary<string, PriceTarget>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(int Row, PriceSectionEntry Entry, string Currency, PriceTarget Target)>();

        foreach (var (row, entry, currency) in entries)
        {
            var pricelistId = entry.PriceListId.WhiteSpaceToNull() ?? effective.GetValueOrDefault($"{currency}|{rows[row].Product.Id}");
            result.Add((row, entry, currency, await GetTargetAsync(store, currency, pricelistId, now, targets)));
        }

        return result;
    }

    protected virtual async Task<PriceTarget> GetTargetAsync(Store store, string currency, string pricelistId, DateTime now, IDictionary<string, PriceTarget> targets)
    {
        var id = pricelistId.WhiteSpaceToNull()?.Trim();
        var key = $"{currency}|{id}";

        if (!targets.TryGetValue(key, out var target))
        {
            target = await ResolveTargetAsync(store, currency, id, now);
            targets[key] = target;
        }

        return target;
    }

    protected virtual async Task<PriceTarget> ResolveTargetAsync(Store store, string currency, string pricelistId, DateTime now)
    {
        var target = AbstractTypeFactory<PriceTarget>.TryCreateInstance();
        target.Currency = currency;
        var assignments = await storePricelists.GetAssignmentsAsync(store, currency, now);

        if (pricelistId != null)
        {
            var named = assignments.Where(x => x.PricelistId.EqualsIgnoreCase(pricelistId)).ToList();
            target.Assignment = named.FirstOrDefault(storePricelists.HasAcceptablePriority);

            if (target.Assignment == null)
            {
                target.Error = named.Count == 0
                    ? $"Price list '{pricelistId}' does not reach store '{store.Id}' in {currency}: its customers would not see the price."
                    : $"Price list '{pricelistId}' reaches store '{store.Id}' in {currency} only with a priority below 0: its customers would not see the price.";
                return target;
            }
        }
        else
        {
            target.Assignment = storePricelists.GetBaseAssignment(assignments);
        }

        if (target.Assignment == null)
        {
            PlanNewPricelist(store, target);
        }
        else
        {
            target.Pricelist = target.Assignment.Pricelist;
            target.Warnings.Add(await GetReachWarningAsync(store, target));
        }

        target.Warnings.AddRange(GetHigherPriorityWarnings(target, assignments));
        target.SamePriorityPricelists = GetSamePriorityPricelists(target, assignments);

        return target;
    }

    // As DefaultPricingPriorityFilterPolicy: the storefront takes the price of the highest priority list holding one.
    protected virtual IList<string> GetHigherPriorityWarnings(PriceTarget target, IList<PricelistAssignment> assignments)
    {
        var warnings = new List<string>();
        var priority = target.Assignment?.Priority ?? target.NewAssignment.Priority;
        var higher = assignments.Where(x => x.Priority > priority).ToList();
        var unconditional = higher.Where(x => !storePricelists.HasConditions(x)).Select(x => x.PricelistId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var conditional = higher.Where(x => storePricelists.HasConditions(x)).Select(x => x.PricelistId).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        if (unconditional > 0)
        {
            warnings.Add(unconditional == 1
                ? $"1 price list without conditions and a higher priority gives every customer of the store its prices in {target.Currency} for the " +
                    "products it holds."
                : $"{unconditional} price lists without conditions and a higher priority give every customer of the store their prices in " +
                    $"{target.Currency} for the products they hold.");
        }

        if (conditional > 0)
        {
            warnings.Add($"{(conditional == 1 ? "1 price list" : $"{conditional} price lists")} with conditions and a higher priority " +
                $"may give some customers of the store another price in {target.Currency}.");
        }

        return warnings;
    }

    protected virtual IList<Pricelist> GetSamePriorityPricelists(PriceTarget target, IList<PricelistAssignment> assignments)
    {
        var priority = target.Assignment?.Priority ?? target.NewAssignment.Priority;

        return assignments
            .Where(x => x.Priority == priority && !storePricelists.HasConditions(x) && !x.PricelistId.EqualsIgnoreCase(target.Pricelist.Id))
            .Select(x => x.Pricelist)
            .DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    protected virtual void PlanNewPricelist(Store store, PriceTarget target)
    {
        var storeName = store.Name ?? store.Id;

        var pricelist = AbstractTypeFactory<Pricelist>.TryCreateInstance();
        pricelist.Id = Guid.NewGuid().ToString("N");
        pricelist.Name = GetNewPricelistName(store, target.Currency);
        pricelist.Currency = target.Currency;

        var assignment = AbstractTypeFactory<PricelistAssignment>.TryCreateInstance();
        assignment.Id = Guid.NewGuid().ToString("N");
        assignment.Name = pricelist.Name;
        assignment.PricelistId = pricelist.Id;
        assignment.StoreId = store.Id;
        assignment.Priority = 1;

        target.Pricelist = pricelist;
        target.NewAssignment = assignment;
        target.Warnings.Add($"Creates the price list '{pricelist.Name}' and assigns it to the store '{storeName}' only, so the other stores of " +
            "its catalog are not affected.");
    }

    protected virtual string GetNewPricelistName(Store store, string currency)
    {
        var storeName = store.Name ?? store.Id;
        var suffix = $" {currency}";

        return storeName.Length + suffix.Length <= MaxNameLength
            ? storeName + suffix
            : storeName[..(MaxNameLength - suffix.Length)].TrimEnd() + suffix;
    }

    protected virtual async Task<string> GetReachWarningAsync(Store store, PriceTarget target)
    {
        var assignedTo = target.Assignment.StoreId.EqualsIgnoreCase(store.Id) ? "assigned to the store" : "assigned to the store's catalog";
        var others = Math.Max(0, await storePricelists.CountStoresAsync(target.Pricelist.Id) - 1);
        var reach = others switch
        {
            0 => "it reaches this store only",
            1 => "it reaches this store and 1 other store",
            _ => $"it reaches this store and {others} other stores",
        };

        return $"Prices in {target.Currency} go into the price list '{target.Pricelist.Name}', {assignedTo}: {reach}.";
    }

    protected virtual void PlanEntry(ProductSetupRow row, PricePartPlan plan, PriceSectionEntry entry, string currency, PriceTarget target, IList<Price> allPrices)
    {
        if (target.Error != null)
        {
            plan.Errors.Add(target.Error);
            return;
        }

        var prices = GetCurrentPrices(row, target, allPrices);
        var changes = plan.Changes.Count;
        var errors = plan.Errors.Count;

        PlanBasePrice(row, plan, entry, currency, target, prices);

        if (entry.Tiers != null && plan.Errors.Count == errors)
        {
            PlanTiers(row, plan, entry, currency, target, prices);
        }

        if (plan.Errors.Count > errors || plan.Changes.Count == changes)
        {
            return;
        }

        CompleteEntryPlan(row, plan, currency, target, prices);
        WarnOfSamePriorityPrice(row, plan, currency, target, allPrices);
    }

    protected virtual IList<Price> GetCurrentPrices(ProductSetupRow row, PriceTarget target, IList<Price> allPrices)
    {
        return row.IsNewProduct || target.IsNew
            ? []
            : allPrices.Where(x => x.ProductId.EqualsIgnoreCase(row.Product.Id) && x.PricelistId.EqualsIgnoreCase(target.Pricelist.Id)).ToList();
    }

    protected virtual void CompleteEntryPlan(ProductSetupRow row, PricePartPlan plan, string currency, PriceTarget target, IList<Price> prices)
    {
        if (HasTierPrices(plan, prices, row.Product.Id, target.Pricelist.Id) && !HasBasePrice(plan, prices, row.Product.Id, target.Pricelist.Id))
        {
            plan.Warnings.Add($"SKU '{row.Sku}' has quantity prices in {currency} but no price for quantity 1, the storefront's base price.");
        }

        plan.RequirePermission(PricingPermissions.Update);

        if (target.IsNew)
        {
            plan.RequirePermission(PricingPermissions.Create);
            plan.NewPricelists.Add(target.Pricelist);
            plan.NewAssignments.Add(target.NewAssignment);
            plan.AddChange($"price.{currency}.price_list", null, $"{target.Pricelist.Name} (new)");
        }

        plan.Warnings.AddDistinct([.. target.Warnings]);
    }

    // As DefaultPricingPriorityFilterPolicy: of undated prices in lists of the same priority, the storefront shows the lower.
    protected virtual void WarnOfSamePriorityPrice(ProductSetupRow row, PricePartPlan plan, string currency, PriceTarget target, IList<Price> allPrices)
    {
        var price = plan.SavedPrices.FirstOrDefault(x => x.MinQuantity <= 1 && x.ProductId.EqualsIgnoreCase(row.Product.Id) && x.PricelistId.EqualsIgnoreCase(target.Pricelist.Id));
        if (price == null)
        {
            return;
        }

        var shown = allPrices
            .Where(x => x.MinQuantity <= 1 && x.ProductId.EqualsIgnoreCase(row.Product.Id) && target.SamePriorityPricelists.Any(p => p.Id.EqualsIgnoreCase(x.PricelistId)))
            .MinBy(GetComparedAmount);

        if (shown == null || GetComparedAmount(shown) >= GetComparedAmount(price))
        {
            return;
        }

        var pricelist = target.SamePriorityPricelists.First(x => x.Id.EqualsIgnoreCase(shown.PricelistId));
        plan.Warnings.Add($"The price list '{pricelist.Name}' has the same priority and a lower price of SKU '{row.Sku}' in {currency}, " +
            $"{FormatPrice(shown)}: the storefront shows that one.");
    }

    protected virtual decimal GetComparedAmount(Price price)
    {
        return Math.Min(price.Sale ?? price.List, price.List);
    }

    protected virtual void PlanBasePrice(ProductSetupRow row, PricePartPlan plan, PriceSectionEntry entry, string currency, PriceTarget target, IList<Price> prices)
    {
        if (!entry.HasList && !entry.HasSale)
        {
            return;
        }

        var candidates = prices.Where(x => x.MinQuantity <= 1).ToList();
        var current = candidates.FirstOrDefault();

        if (candidates.Count > 1)
        {
            plan.Warnings.Add($"The price list '{target.Pricelist.Name}' holds {candidates.Count} prices of SKU '{row.Sku}' for quantity 1: the first " +
                "one changes, the others stay as they are.");
        }

        if (entry.HasList && entry.List == null)
        {
            PlanBasePriceRemoval(plan, entry, currency, current);
            return;
        }

        if (current == null && !entry.HasList)
        {
            plan.Errors.Add($"SKU '{row.Sku}' has no price in {currency} yet: a sale price needs a list price too.");
            return;
        }

        PlanBasePriceChange(row, plan, entry, currency, target, current);
    }

    protected virtual void PlanBasePriceRemoval(PricePartPlan plan, PriceSectionEntry entry, string currency, Price current)
    {
        if (entry.Sale != null)
        {
            plan.Errors.Add($"list: null removes the price in {currency}, so it takes no sale price.");
        }
        else if (current != null)
        {
            plan.DeletedPrices.Add(current);
            plan.AddChange($"price.{currency}.list", current.List, null);
            plan.AddChange($"price.{currency}.sale", current.Sale, null);
        }
    }

    protected virtual void PlanBasePriceChange(ProductSetupRow row, PricePartPlan plan, PriceSectionEntry entry, string currency, PriceTarget target, Price current)
    {
        var price = current ?? CreatePrice(row, target, 1);
        var (list, sale) = (current?.List, current?.Sale);

        if (entry.HasList)
        {
            price.List = entry.List.Value;
        }

        if (entry.HasSale)
        {
            price.Sale = entry.Sale;
        }

        if (!Validate(price, currency, plan) || (current != null && list == price.List && sale == price.Sale))
        {
            return;
        }

        plan.SavedPrices.Add(price);
        plan.AddChange($"price.{currency}.list", list, price.List);
        plan.AddChange($"price.{currency}.sale", sale, price.Sale);
    }

    // A current quantity the tiers leave out loses its price, and a quantity they keep loses its other prices.
    protected virtual void PlanTiers(ProductSetupRow row, PricePartPlan plan, PriceSectionEntry entry, string currency, PriceTarget target, IList<Price> prices)
    {
        var tiers = entry.Tiers;

        if (tiers.Any(x => x == null || x.Quantity <= 1))
        {
            plan.Errors.Add($"Each quantity price in {currency} names a quantity above 1, with its list price: the price for quantity 1 is list and sale.");
            return;
        }

        var repeated = tiers.GroupBy(x => x.Quantity).Where(x => x.Count() > 1).Select(x => x.Key.ToString(CultureInfo.InvariantCulture)).ToList();
        if (repeated.Count > 0)
        {
            plan.Errors.Add($"Two quantity prices in {currency} for quantity {string.Join(", ", repeated)}: a quantity has one price.");
            return;
        }

        var current = prices.Where(x => x.MinQuantity > 1).ToList();
        var before = FormatTiers(current);
        var planned = new List<Price>();
        var changed = new List<Price>();

        foreach (var tier in tiers.OrderBy(x => x.Quantity))
        {
            var existing = current.FirstOrDefault(x => x.MinQuantity == tier.Quantity);
            var price = existing ?? CreatePrice(row, target, tier.Quantity);

            if (existing == null || existing.List != tier.List || existing.Sale != tier.Sale)
            {
                changed.Add(price);
            }

            price.List = tier.List;
            price.Sale = tier.Sale;

            if (!Validate(price, currency, plan))
            {
                return;
            }

            planned.Add(price);
        }

        plan.SavedPrices.AddRange(changed);
        plan.DeletedPrices.AddRange(current.Where(x => !planned.Any(p => ReferenceEquals(p, x))));
        plan.AddChange($"price.{currency}.tiers", before, FormatTiers(planned));
    }

    protected virtual bool HasBasePrice(PricePartPlan plan, IList<Price> prices, string productId, string pricelistId)
    {
        return plan.SavedPrices.Any(x => x.MinQuantity <= 1 && x.ProductId.EqualsIgnoreCase(productId) && x.PricelistId.EqualsIgnoreCase(pricelistId)) ||
            prices.Any(x => x.MinQuantity <= 1 && !plan.DeletedPrices.Any(d => ReferenceEquals(d, x)));
    }

    protected virtual bool HasTierPrices(PricePartPlan plan, IList<Price> prices, string productId, string pricelistId)
    {
        return plan.SavedPrices.Any(x => x.MinQuantity > 1 && x.ProductId.EqualsIgnoreCase(productId) && x.PricelistId.EqualsIgnoreCase(pricelistId)) ||
            prices.Any(x => x.MinQuantity > 1 && !plan.DeletedPrices.Any(d => ReferenceEquals(d, x)));
    }

    protected virtual Price CreatePrice(ProductSetupRow row, PriceTarget target, int quantity)
    {
        var price = AbstractTypeFactory<Price>.TryCreateInstance();
        price.PricelistId = target.Pricelist.Id;
        price.Currency = target.Currency;
        price.ProductId = row.Product.Id;
        price.MinQuantity = quantity;

        return price;
    }

    // The validator REST checks prices with: what it refuses, the plan refuses.
    protected virtual bool Validate(Price price, string currency, PricePartPlan plan)
    {
        var result = priceValidator.Validate(price);

        if (result.IsValid)
        {
            return true;
        }

        plan.Errors.Add($"The price in {currency} for quantity {price.MinQuantity} is refused: {string.Join(" ", result.Errors.Select(x => x.ErrorMessage))}");

        return false;
    }

    protected virtual string FormatTiers(IEnumerable<Price> prices)
    {
        var text = string.Join(", ", prices
            .OrderBy(x => x.MinQuantity)
            .Select(x => $"{x.MinQuantity}: {FormatPrice(x)}"));

        return text.Length == 0 ? null : text;
    }

    protected virtual string FormatPrice(Price price)
    {
        return price.Sale == null ? Format(price.List) : $"{Format(price.List)} (sale {Format(price.Sale.Value)})";
    }
}
