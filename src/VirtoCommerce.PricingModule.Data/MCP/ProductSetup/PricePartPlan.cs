using System.Collections.Generic;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.PricingModule.Core.Model;

namespace VirtoCommerce.PricingModule.Data.MCP.ProductSetup;

// The price part's plan of a product row: the changes the preview shows, and what the apply saves. The prices are
// copies; a new price list and its assignment are shared by every row of the call that needs them, and saved once.
public class PricePartPlan : McpSetupPartPlan
{
    public IList<Price> SavedPrices { get; set; } = [];

    public IList<Price> DeletedPrices { get; set; } = [];

    public IList<Pricelist> NewPricelists { get; set; } = [];

    public IList<PricelistAssignment> NewAssignments { get; set; } = [];
}
