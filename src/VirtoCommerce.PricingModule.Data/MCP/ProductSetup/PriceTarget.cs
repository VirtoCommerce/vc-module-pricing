using System.Collections.Generic;
using VirtoCommerce.PricingModule.Core.Model;

namespace VirtoCommerce.PricingModule.Data.MCP.ProductSetup;

// The price list a currency's prices of a call go into (PriceProductSetupPart): an existing one that reaches the store, or
// a new one assigned to the store, or the reason none can take them. The warnings tell the approver how far they reach.
public class PriceTarget
{
    public string Currency { get; set; }

    public Pricelist Pricelist { get; set; }

    // The existing assignment that reaches the store; null for a new price list.
    public PricelistAssignment Assignment { get; set; }

    public bool IsNew => NewAssignment != null;

    // A new price list's assignment to the store.
    public PricelistAssignment NewAssignment { get; set; }

    public string Error { get; set; }

    public IList<string> Warnings { get; set; } = [];
}
