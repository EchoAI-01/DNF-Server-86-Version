using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class AutoRepairContract
{
    internal static readonly ContractId Id = new("auto-repair");
    internal static readonly ContractActionKey Use = new(Id, new("use"));
    internal const string Counter = "premium_auto_repair_used";
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.AutoRepair,
        ServiceSlot: 6, Benefit: PremiumBenefit.AutoRepair,
        Actions: [new(Use.Action, [new(Counter, r => r.AutoRepairDailyLimit)], Counter)]);
}
