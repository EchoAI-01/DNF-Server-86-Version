using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class FastPotContract
{
    internal static readonly ContractId Id = new("fast-pot");
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.FastPot,
        ServiceSlot: 7);
}
