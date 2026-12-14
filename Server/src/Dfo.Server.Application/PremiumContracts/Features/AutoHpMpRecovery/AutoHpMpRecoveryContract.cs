using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class AutoHpMpRecoveryContract
{
    internal static readonly ContractId Id = new("auto-hp-mp-recovery");
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.AutoHpMpRecovery,
        ServiceSlot: 4);
}
