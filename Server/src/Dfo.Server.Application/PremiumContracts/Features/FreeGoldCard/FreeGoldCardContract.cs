using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class FreeGoldCardContract
{
    internal static readonly ContractId Id = new("free-gold-card");
    internal static readonly ContractActionKey Use = new(Id, new("use"));
    internal const string Counter = "premium_free_gold_card_used";
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.FreeGoldCard,
        ServiceSlot: 0, Benefit: PremiumBenefit.FreeGoldCard,
        Actions: [new(Use.Action, [new(Counter, r => r.FreeGoldCardDailyLimit)], Counter)]);
}
