using VirtoCommerce.MCP.Core.Roles;
using PricingPermissions = VirtoCommerce.PricingModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.PricingModule.Data.MCP;

// Pricing's permissions in Catalog's catalog manager role, for the MCP module's Agent setup. The price part of a product's
// setup adds pricing:read and pricing:update itself; these are the ones it does not name.
public static class PricingRolePermissions
{
    public static McpRolePermission[] ForCatalogManager()
    {
        return
        [
            new McpRolePermission { Name = PricingPermissions.Access, Reason = "The Pricing screens that the agent's answers link to." },
            new McpRolePermission { Name = PricingPermissions.Create, Reason = "A price list, which the price part adds when no price list reaches the store." },
        ];
    }
}
