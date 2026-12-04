using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Moq;
using VirtoCommerce.AssetsModule.Core.Assets;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.PricingModule.Core.Model;
using VirtoCommerce.PricingModule.Core.Model.Search;
using VirtoCommerce.PricingModule.Core.Services;
using VirtoCommerce.PricingModule.Data.Validators;
using VirtoCommerce.PricingModule.Web.Controllers.Api;
using Xunit;

namespace VirtoCommerce.PricingModule.Test;

public class PricingModuleControllerPagingTests
{
    private const string ProductId = "product";
    private const string PricelistId = "pricelist-0";

    private readonly List<int> _takes = [];
    private readonly List<string> _deletedIds = [];

    [Fact]
    public async Task DeleteProductPrices_DeletesPricesFromAllPages()
    {
        var prices = CreatePrices(250);
        var controller = CreateController(prices, []);

        await controller.DeleteProductPrices(PricelistId, [ProductId]);

        Assert.Equal(prices.Select(x => x.Id), _deletedIds);
        AssertPaged();
    }

    [Fact]
    public async Task GetProductPriceLists_ReturnsAllPriceListsWithTheirPrices()
    {
        var prices = CreatePrices(250);
        var pricelists = Enumerable.Range(0, 150).Select(x => new Pricelist { Id = $"pricelist-{x}" }).ToList();
        var controller = CreateController(prices, pricelists);

        var result = await controller.GetProductPriceLists(ProductId);

        var returned = ((IEnumerable<Pricelist>)Assert.IsType<OkObjectResult>(result.Result).Value).ToList();
        Assert.Equal(pricelists.Count, returned.Count);
        Assert.Equal(prices.Count, returned.Single(x => x.Id == PricelistId).Prices.Count);
        AssertPaged();
    }

    private void AssertPaged()
    {
        Assert.True(_takes.Count > 2);
        Assert.All(_takes, x => Assert.NotEqual(int.MaxValue, x));
    }

    private static List<Price> CreatePrices(int count)
    {
        return [.. Enumerable.Range(0, count).Select(x => new Price { Id = $"price-{x}", ProductId = ProductId, PricelistId = PricelistId })];
    }

    private PricingModuleController CreateController(List<Price> prices, List<Pricelist> pricelists)
    {
        var priceSearchService = new Mock<IPriceSearchService>();
        priceSearchService
            .Setup(x => x.SearchAsync(It.IsAny<PricesSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((PricesSearchCriteria criteria, bool _) =>
            {
                _takes.Add(criteria.Take);
                return new PriceSearchResult { TotalCount = prices.Count, Results = [.. prices.Skip(criteria.Skip).Take(criteria.Take)] };
            });

        var pricelistSearchService = new Mock<IPricelistSearchService>();
        pricelistSearchService
            .Setup(x => x.SearchAsync(It.IsAny<PricelistSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((PricelistSearchCriteria criteria, bool _) =>
            {
                _takes.Add(criteria.Take);
                return new PricelistSearchResult { TotalCount = pricelists.Count, Results = [.. pricelists.Skip(criteria.Skip).Take(criteria.Take)] };
            });

        var priceService = new Mock<IPriceService>();
        priceService
            .Setup(x => x.DeleteAsync(It.IsAny<IList<string>>(), It.IsAny<bool>()))
            .Callback<IList<string>, bool>((ids, _) => _deletedIds.AddRange(ids))
            .Returns(Task.CompletedTask);

        return new PricingModuleController(
            priceSearchService.Object,
            priceService.Object,
            pricelistSearchService.Object,
            new Mock<IPricelistService>().Object,
            new Mock<IPricelistAssignmentSearchService>().Object,
            new Mock<IPricelistAssignmentService>().Object,
            new Mock<IPricingEvaluatorService>().Object,
            new Mock<IItemService>().Object,
            new Mock<IMergedPriceSearchService>().Object,
            new Mock<IBlobUrlResolver>().Object,
            new Mock<AbstractValidator<Pricelist>>().Object,
            new ProductPriceValidator(new PriceValidator()));
    }
}
