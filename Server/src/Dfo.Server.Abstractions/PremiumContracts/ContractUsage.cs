using System.Collections.Immutable;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.PremiumContracts;

public readonly record struct ContractSubject(AccountId Account, CharacterId Character);
public enum ContractDenial { None, Inactive, Exhausted }
public sealed record CounterUsage(string Key, int Used, int Limit)
{
    public int Remaining => Math.Max(Limit - Used, 0);
}

public sealed record ContractUsageView(bool Active, ImmutableArray<CounterUsage> Counters)
{
    public int? Remaining => Counters.IsEmpty ? null : Counters.Min(x => x.Remaining);
    public ContractDenial Denial => !Active ? ContractDenial.Inactive :
        Remaining == 0 ? ContractDenial.Exhausted : ContractDenial.None;
    public int? Available => Active ? Remaining : 0;
}

public sealed record ContractConsumption(ContractSubject Subject, ContractActionKey Action,
    DateTimeOffset At, ImmutableArray<ContractDebit> Debits);
public sealed record ContractDebit(string Key, PremiumServiceUsageRow? Expected, int Next);
