using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Moq;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.PricingModule.Core.MCP.ProductSetup;
using VirtoCommerce.PricingModule.Core.Model;
using VirtoCommerce.PricingModule.Core.Model.Search;
using VirtoCommerce.PricingModule.Core.Services;
using VirtoCommerce.PricingModule.Data.MCP;
using VirtoCommerce.PricingModule.Data.MCP.ProductSetup;
using VirtoCommerce.PricingModule.Data.MCP.StoreSetup;
using VirtoCommerce.PricingModule.Data.Services;
using VirtoCommerce.PricingModule.Data.Validators;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using VirtoCommerce.StoreModule.Core.Model.Search;
using VirtoCommerce.StoreModule.Core.Services;
using static VirtoCommerce.PricingModule.Test.MCP.PricingSetupTestData;

namespace VirtoCommerce.PricingModule.Test.MCP;

// Pricing's setup parts over the test data: the search services page as the platform's do and return copies, the price
// searches are logged, the saves and deletes write into the data and are logged, the evaluator prices the products from
// the data as the storefront does, and the validator is REST's own.
public static class PricingSetupTestContext
{
    // A section is read as Catalog's row reader reads it: the names the agent writes, an unknown field refused.
    private static readonly JsonSerializerOptions ReadOptions = new(McpSerialization.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static PriceProductSetupPart CreatePart(PricingSetupTestData data)
    {
        return new PriceProductSetupPart(CreateStorePricelists(data), CreateEvaluator(data), CreatePriceSearchService(data), CreatePriceService(data),
            CreatePricelistService(data), CreateAssignmentService(data), new PriceValidator(), new ProductSetupFindings());
    }

    public static PricingStoreSetupPart CreateStorePart(PricingSetupTestData data)
    {
        return new PricingStoreSetupPart(CreateStorePricelists(data), CreatePriceSearchService(data), new StoreSetupFindings());
    }

    public static StorePricelists CreateStorePricelists(PricingSetupTestData data)
    {
        return new StorePricelists(CreateAssignmentSearchService(data), CreateStoreSearchService(data));
    }

    public static PriceProductSection Read(string json)
    {
        return JsonSerializer.Deserialize<PriceProductSection>(json, ReadOptions);
    }

    public static ProductSetupRow CreateRow(int number, string productId, string sku, string priceJson, bool isNew = false)
    {
        var row = new ProductSetupRow
        {
            Number = number,
            Sku = sku,
            Product = new CatalogProduct { Id = productId, Code = sku, Name = $"Product {sku}", CatalogId = CatalogX },
            IsNewProduct = isNew,
        };

        if (priceJson != null)
        {
            row.Sections[PriceProductSetupPart.PartName] = Read(priceJson);
        }

        return row;
    }

    public static ProductSetupContext CreateContext(PricingSetupTestData data, string storeId = StoreX, params CatalogProduct[] products)
    {
        return new ProductSetupContext { Store = data.GetStore(storeId), Products = products.ToList() };
    }

    private static IPricelistAssignmentSearchService CreateAssignmentSearchService(PricingSetupTestData data)
    {
        var service = new Mock<IPricelistAssignmentSearchService>();
        service
            .Setup(x => x.SearchAsync(It.IsAny<PricelistAssignmentsSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((PricelistAssignmentsSearchCriteria criteria, bool _) =>
            {
                var found = data.Assignments
                    .Where(x => criteria.PriceListIds.IsNullOrEmpty() || criteria.PriceListIds.Contains(x.PricelistId))
                    .Where(x => criteria.StoreIds.IsNullOrEmpty() || criteria.StoreIds.Contains(x.StoreId))
                    .Where(x => criteria.CatalogIds.IsNullOrEmpty() || criteria.CatalogIds.Contains(x.CatalogId))
                    .ToList();

                return new PricelistAssignmentSearchResult
                {
                    TotalCount = found.Count,
                    Results = found.Skip(criteria.Skip).Take(criteria.Take).Select(x =>
                    {
                        // As the repository loads an assignment: with its price list.
                        var copy = x.CloneTyped();
                        var pricelist = data.Pricelists.First(p => p.Id == x.PricelistId);
                        copy.Pricelist = new Pricelist { Id = pricelist.Id, Name = pricelist.Name, Currency = pricelist.Currency };
                        return copy;
                    }).ToList(),
                };
            });

        return service.Object;
    }

    private static IStoreSearchService CreateStoreSearchService(PricingSetupTestData data)
    {
        var service = new Mock<IStoreSearchService>();
        service
            .Setup(x => x.SearchAsync(It.IsAny<StoreSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((StoreSearchCriteria criteria, bool _) => new StoreSearchResult
            {
                TotalCount = data.Stores.Count,
                Results = data.Stores.Skip(criteria.Skip).Take(criteria.Take).ToList(),
            });

        return service.Object;
    }

    private static IPriceSearchService CreatePriceSearchService(PricingSetupTestData data)
    {
        var service = new Mock<IPriceSearchService>();
        service
            .Setup(x => x.SearchAsync(It.IsAny<PricesSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((PricesSearchCriteria criteria, bool clone) =>
            {
                data.PriceSearches.Add(criteria);
                var found = data.Prices
                    .Where(x => criteria.PriceListIds.IsNullOrEmpty() || criteria.PriceListIds.Contains(x.PricelistId))
                    .Where(x => criteria.ProductIds.IsNullOrEmpty() || criteria.ProductIds.Contains(x.ProductId))
                    // In PriceSearchService's default order: by list price, then by id.
                    .OrderBy(x => x.List)
                    .ThenBy(x => x.Id, StringComparer.Ordinal)
                    .ToList();

                return new PriceSearchResult
                {
                    TotalCount = found.Count,
                    Results = found.Skip(criteria.Skip).Take(criteria.Take).Select(x => clone && !data.SearchReturnsStoredPrices ? x.CloneTyped() : x).ToList(),
                };
            });

        return service.Object;
    }

    private static IPriceService CreatePriceService(PricingSetupTestData data)
    {
        var service = new Mock<IPriceService>();
        service
            .Setup(x => x.SaveChangesAsync(It.IsAny<IList<Price>>()))
            .Returns((IList<Price> prices) =>
            {
                foreach (var price in prices)
                {
                    var stored = price.CloneTyped();
                    stored.Id ??= $"price-{data.Prices.Count + 1}";
                    var index = data.Prices.FindIndex(x => x.Id == stored.Id);
                    if (index >= 0)
                    {
                        data.Prices[index] = stored;
                    }
                    else
                    {
                        data.Prices.Add(stored);
                    }
                }

                data.Writes.Add($"save prices {string.Join(", ", prices.Select(x => $"{x.ProductId} {x.Currency} {x.MinQuantity}"))}");
                return Task.CompletedTask;
            });
        service
            .Setup(x => x.DeleteAsync(It.IsAny<IList<string>>(), It.IsAny<bool>()))
            .Returns((IList<string> ids, bool _) =>
            {
                data.Prices.RemoveAll(x => ids.Contains(x.Id));
                data.Writes.Add($"delete prices {string.Join(", ", ids)}");
                return Task.CompletedTask;
            });

        return service.Object;
    }

    private static IPricelistService CreatePricelistService(PricingSetupTestData data)
    {
        var service = new Mock<IPricelistService>();
        service
            .Setup(x => x.SaveChangesAsync(It.IsAny<IList<Pricelist>>()))
            .Returns((IList<Pricelist> pricelists) =>
            {
                data.Pricelists.AddRange(pricelists.Select(x => x.CloneTyped()));
                data.Writes.Add($"save price lists {string.Join(", ", pricelists.Select(x => x.Name))}");
                return Task.CompletedTask;
            });

        return service.Object;
    }

    private static IPricelistAssignmentService CreateAssignmentService(PricingSetupTestData data)
    {
        var service = new Mock<IPricelistAssignmentService>();
        service
            .Setup(x => x.SaveChangesAsync(It.IsAny<IList<PricelistAssignment>>()))
            .Returns((IList<PricelistAssignment> assignments) =>
            {
                data.Assignments.AddRange(assignments.Select(x => x.CloneTyped()));
                data.Writes.Add($"save assignments {string.Join(", ", assignments.Select(x => $"{x.Name} to {x.StoreId ?? x.CatalogId} priority {x.Priority}"))}");
                return Task.CompletedTask;
            });

        return service.Object;
    }

    // The storefront's prices, as PricingEvaluatorService gives them from the data; each context it is asked with is logged.
    private static IPricingEvaluatorService CreateEvaluator(PricingSetupTestData data)
    {
        var service = new Mock<IPricingEvaluatorService>();
        service
            .Setup(x => x.EvaluateProductPricesAsync(It.IsAny<PriceEvaluationContext>()))
            .ReturnsAsync((PriceEvaluationContext context) =>
            {
                data.EvaluationContexts.Add(context);
                return Evaluate(data, context);
            });

        return service.Object;
    }

    // As PricingEvaluatorService: the price lists whose assignments reach the store or its catalog in the currency, with dates
    // covering the moment and conditions the context meets, each once with the priority of its first such assignment; their
    // prices of the products with dates covering the moment, of which Pricing's own DefaultPricingPriorityFilterPolicy keeps,
    // per quantity, the price of the highest priority, then the cheaper one; and for a variation without prices, its main
    // product's, without an id (PostProcessPrices).
    private static List<Price> Evaluate(PricingSetupTestData data, PriceEvaluationContext context)
    {
        var now = context.CertainDate ?? DateTime.UtcNow;

        context.Pricelists = data.Assignments
            .Where(x => (context.StoreId != null && x.StoreId == context.StoreId) || (context.CatalogId != null && x.CatalogId == context.CatalogId))
            .Where(x => data.Pricelists.First(p => p.Id == x.PricelistId).Currency == context.Currency)
            .Where(x => (x.StartDate == null || now >= x.StartDate) && (x.EndDate == null || x.EndDate >= now))
            .Where(x => x.DynamicExpression?.IsSatisfiedBy(context) != false)
            .DistinctBy(x => x.PricelistId)
            .OrderByDescending(x => x.Priority)
            .ThenByDescending(x => x.Name)
            .Select(x => new Pricelist { Id = x.PricelistId, Currency = context.Currency, Priority = x.Priority })
            .ToList();
        context.PricelistIds = context.Pricelists.Select(x => x.Id).ToList();

        var prices = data.Prices
            .Where(x => context.ProductIds.Contains(x.ProductId) && context.PricelistIds.Contains(x.PricelistId))
            .Where(x => context.Quantity >= x.MinQuantity || context.Quantity == 0)
            .Where(x => (x.StartDate == null || x.StartDate <= now) && (x.EndDate == null || x.EndDate > now))
            .Select(x => x.CloneTyped())
            .ToList();
        var result = new DefaultPricingPriorityFilterPolicy().FilterPrices(prices, context).ToList();

        var variationIds = context.ProductIds.Except(result.Select(x => x.ProductId)).Where(data.MainProductIds.ContainsKey).ToList();
        if (variationIds.Count == 0)
        {
            return result;
        }

        var mainContext = context.CloneTyped();
        mainContext.ProductIds = variationIds.Select(x => data.MainProductIds[x]).Distinct().ToList();

        foreach (var price in Evaluate(data, mainContext))
        {
            foreach (var variationId in variationIds.Where(x => data.MainProductIds[x] == price.ProductId))
            {
                var inherited = price.CloneTyped();
                inherited.Id = null;
                inherited.ProductId = variationId;
                result.Add(inherited);
            }
        }

        return result;
    }
}
