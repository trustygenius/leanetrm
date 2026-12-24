using OpenEtrm.Api.Power;

namespace OpenEtrm.Api.Modules;

// D570 Host composition root: selects enabled product modules for this deployment.
// Core files query HostProductModules.Default through the Core ProductModuleRegistry
// contracts and never reference product-module types directly.
internal static class HostProductModules
{
    internal static ProductModuleRegistry Default { get; } = new([new PowerModule { DeliverySupply = GasDeliverySupply.Read }]);
}
