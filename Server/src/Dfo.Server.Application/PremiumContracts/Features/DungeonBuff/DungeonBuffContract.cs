using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class DungeonBuffContract
{
    internal static readonly ContractId Id = new("dungeon-buff");
    internal static readonly ContractActionKey Use = new(Id, new("use"));
    internal const string Counter = "premium_dungeon_buff_used";
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.DungeonBuff,
        ServiceSlot: 3, Benefit: PremiumBenefit.DungeonBuff,
        Actions: [new(Use.Action, [new(Counter, r => r.DungeonBuffDailyLimit)], Counter)]);
}
