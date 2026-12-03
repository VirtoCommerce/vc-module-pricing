using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace VirtoCommerce.PricingModule.Core.MCP.ProductSetup;

// Pricing's section of a product row, "price": the product's prices in the store, one entry per currency. A row writes
// one entry as an object and several as a list:
// { "list": 24.00, "sale": 21.00, "tiers": [ { "quantity": 25, "list": 19.00 }, { "quantity": 100, "list": 17.50 } ] }.
// The description is the shape the agent is told when it writes the section wrong.
[JsonConverter(typeof(PriceProductSectionConverter))]
[Description("The product's prices in the store, in its default currency: { \"list\": 24.00, \"sale\": 21.00, \"tiers\": [ { \"quantity\": 25, " +
    "\"list\": 19.00 } ] }. sale and tiers are optional, tiers being the complete list of prices from larger quantities on; currency and " +
    "price_list_id may be added, and several currencies are a list of such objects. Without price_list_id, the prices go into the price " +
    "list the storefront takes the product's price from now; for a product without one, into the price list every customer of the store " +
    "gets, or a new one. A field left out keeps its value, but each tier is given whole (its sale left out removes it); sale null removes " +
    "the sale price, list null removes the price.")]
public class PriceProductSection
{
    public IList<PriceSectionEntry> Prices { get; set; } = [];
}
