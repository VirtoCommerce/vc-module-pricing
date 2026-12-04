using System.Collections.Generic;
using VirtoCommerce.PricingModule.Core.Model;

namespace VirtoCommerce.PricingModule.Data.MCP.ProductSetup;

public class PriceTarget
{
    public string Currency { get; set; }

    public Pricelist Pricelist { get; set; }

    // The existing assignment that reaches the store; null for a new price list.
    public PricelistAssignment Assignment { get; set; }

    public bool IsNew => NewAssignment != null;

    public PricelistAssignment NewAssignment { get; set; }

    public string Error { get; set; }

    public IList<string> Warnings { get; set; } = [];
}
