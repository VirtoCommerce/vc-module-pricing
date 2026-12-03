using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace VirtoCommerce.PricingModule.Core.MCP.ProductSetup;

// One currency's prices of a product in the store: list and sale for quantity 1, and the prices from larger quantities
// on. A field the row leaves out keeps the product's price; list or sale sent as null removes it, so the setters note
// which fields the row names.
public class PriceSectionEntry
{
    private decimal? _list;
    private decimal? _sale;

    // The store's default currency when left out.
    public string Currency { get; set; }

    // The price list the prices go into; left out, the one the storefront takes the product's price from now, or for a
    // product without one, the one every customer of the store gets (or a new one).
    public string PriceListId { get; set; }

    public decimal? List
    {
        get => _list;
        set
        {
            _list = value;
            HasList = true;
        }
    }

    public decimal? Sale
    {
        get => _sale;
        set
        {
            _sale = value;
            HasSale = true;
        }
    }

    // The complete list of prices from larger quantities on: a quantity it leaves out loses its price; left out, the
    // product's quantity prices stay.
    public IList<PriceSectionTier> Tiers { get; set; }

    // The row names list, or sale, null included.
    [JsonIgnore]
    public bool HasList { get; private set; }

    [JsonIgnore]
    public bool HasSale { get; private set; }
}
