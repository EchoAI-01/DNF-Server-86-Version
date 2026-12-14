using System.Collections.Immutable;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class DoublePotContract
{
    internal static readonly ContractId Id = new("double-pot");
    internal static readonly ContractActionKey Use = new(Id, new("use"));
    internal const string Counter = "lottery_double_reward_used";
    internal const string TotalCounter = "lottery_double_reward_total_used";
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.DoublePot,
        ServiceSlot: 1, Benefit: PremiumBenefit.DoublePot,
        Actions: [new(Use.Action, [new(Counter, r => r.DoublePotDailyLimit),
            new(TotalCounter, r => r.DoublePotTotalDailyLimit, FallbackKey: Counter)], Counter, Renew)]);

    // The old round row is also the daily baseline until the first renewal or double draw.
    private static ImmutableArray<ContractDebit> Renew(IPremiumServiceRuleService rules, ImmutableArray<CounterFact> counters)
    {
        var round = counters.Single(x => x.Usage.Key == Counter);
        var total = counters.Single(x => x.Usage.Key == TotalCounter);
        return [new(TotalCounter, total.Row, total.Usage.Used),
            new(Counter, round.Row, rules.DoublePotRenewedUsage(total.Usage.Used))];
    }
}
