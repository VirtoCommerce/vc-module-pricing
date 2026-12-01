namespace VirtoCommerce.PricingModule.Core.MCP.ProductSetup;

// The price of a product from a quantity on: the quantity, above 1, the list price and an optional sale price.
public class PriceSectionTier
{
    public int Quantity { get; set; }

    public decimal List { get; set; }

    public decimal? Sale { get; set; }
}
