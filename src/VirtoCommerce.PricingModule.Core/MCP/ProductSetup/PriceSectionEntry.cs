using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace VirtoCommerce.PricingModule.Core.MCP.ProductSetup;

// A field the row leaves out keeps the product's price, but list or sale sent as null removes it, so the setters note
// which fields the row names.
public class PriceSectionEntry
{
    private decimal? _list;
    private decimal? _sale;

    public string Currency { get; set; }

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

    public IList<PriceSectionTier> Tiers { get; set; }

    [JsonIgnore]
    public bool HasList { get; private set; }

    [JsonIgnore]
    public bool HasSale { get; private set; }
}
