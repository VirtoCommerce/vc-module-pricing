using VirtoCommerce.PricingModule.Core.MCP.ProductSetup;

namespace VirtoCommerce.PricingModule.Test.MCP;

// A solution's own price section entry, with a field the base entry does not have, as a test installs it over
// PriceSectionEntry (AbstractTypeFactory.OverrideType).
public class NotedPriceSectionEntry : PriceSectionEntry
{
    public string Note { get; set; }
}
