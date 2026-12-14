using System.Collections.Immutable;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Application.PremiumContracts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Accounts;

internal sealed class PremiumServiceUsageDomainService(IPremiumServiceDomainService premiums,
    IUsageQuotaDomainService counters, IPremiumServiceRuleService rules, IDailyResetRuleService days,
    IDomainTransactionAccessor transactions, TimeProvider clock, IEventService events,
    ContractRegistry contracts) : IPremiumServiceUsageDomainService
{
    public DateTimeOffset CurrentPeriodStart => days.PeriodStart(clock.GetUtcNow());

    public ValueTask<IReadOnlyList<CharacterPremiumUsageSlotState>> ReadAsync(CharacterId id, CancellationToken token) =>
        ReadAtAsync(id, clock.GetUtcNow(), token);

    public async ValueTask<IReadOnlyList<CharacterPremiumUsageSlotState>> ReadAtAsync(CharacterId id, DateTimeOffset at,
        CancellationToken token)
    {
        var slots = new List<CharacterPremiumUsageSlotState>(contracts.DisplayCounters.Length);
        foreach (var (slot, key) in contracts.DisplayCounters)
            slots.Add(new(slot, CurrentUsage(await RowAsync(id, key, token).ConfigureAwait(false), at)));
        return slots;
    }

    private async ValueTask<PremiumServiceUsageRow?> RowAsync(CharacterId id, string key, CancellationToken ct) =>
        (await counters.ReadAsync(id, UsageQuotaKey.Premium(key), ct).ConfigureAwait(false)).Premium();

    private int CurrentUsage(PremiumServiceUsageRow? row, DateTimeOffset at)
    {
        if (row?.LastConsumedAt is not { } recorded || !days.IsCurrentPeriod(recorded, at)) return 0;
        if (row.UsedCount is < 0 or > 255) throw new InvalidDataException("Invalid premium usage.");
        return row.UsedCount;
    }

    private async ValueTask<ImmutableArray<CounterFact>> ReadCountersAsync(CharacterId id, ContractAction action,
        DateTimeOffset at, CancellationToken ct)
    {
        var facts = ImmutableArray.CreateBuilder<CounterFact>(action.Counters.Length);
        foreach (var counter in action.Counters)
        {
            var row = await RowAsync(id, counter.Key, ct).ConfigureAwait(false);
            var used = row is null && counter.FallbackKey is { } fallback
                ? facts.Single(x => x.Usage.Key == fallback).Usage.Used : CurrentUsage(row, at);
            var limit = counter.Limit(rules);
            if (limit is < 1 or > byte.MaxValue) throw new InvalidDataException($"Invalid limit for {counter.Key}.");
            facts.Add(new(row, new(counter.Key, used, limit)));
        }
        return facts.MoveToImmutable();
    }

    private async ValueTask<bool> ActiveAsync(ContractSubject subject, ContractActionKey key, DateTimeOffset at, CancellationToken ct)
    {
        var entries = await premiums.For(subject.Account).ReadAtAsync(at, ct).ConfigureAwait(false);
        return ContractTermRuleService.IsActive(entries, contracts.ById[key.Contract].Service, at);
    }

    public async ValueTask<ContractUsageView> ReadActionAsync(ContractSubject subject, ContractActionKey action,
        DateTimeOffset at, CancellationToken ct)
    {
        var definition = contracts.Action(action);
        var active = await ActiveAsync(subject, action, at, ct).ConfigureAwait(false);
        var facts = await ReadCountersAsync(subject.Character, definition, at, ct).ConfigureAwait(false);
        return new(active, [.. facts.Select(x => x.Usage)]);
    }

    public async ValueTask<ContractConsumption?> DecideAsync(ContractSubject subject, ContractActionKey action,
        DateTimeOffset at, CancellationToken ct)
    {
        var definition = contracts.Action(action);
        if (!await ActiveAsync(subject, action, at, ct).ConfigureAwait(false)) return null;
        return await DecideActiveAsync(subject, action, definition, at, ct).ConfigureAwait(false);
    }

    private async ValueTask<ContractConsumption?> DecideActiveAsync(ContractSubject subject, ContractActionKey action,
        ContractAction definition, DateTimeOffset at, CancellationToken ct)
    {
        var facts = await ReadCountersAsync(subject.Character, definition, at, ct).ConfigureAwait(false);
        if (facts.Any(x => x.Usage.Remaining == 0 || x.Row?.LastConsumedAt > at)) return null;
        return new(subject, action, at, [.. facts.Select(x => new ContractDebit(x.Usage.Key, x.Row, x.Usage.Used + 1))]);
    }

    public async ValueTask<bool> TryUseAsync(ContractSubject subject, ContractActionKey action, CancellationToken ct)
    {
        RequireWrite();
        var definition = contracts.Action(action);
        var contract = contracts.ById[action.Contract];
        // Immediate uses check eligibility after the account read, then select the current quota period.
        var account = premiums.For(subject.Account);
        var active = contract.Benefit is { } benefit
            ? await account.HasBenefitAsync(benefit, ct).ConfigureAwait(false)
            : await account.IsActiveAsync(contract.Service, ct).ConfigureAwait(false);
        if (!active) return false;
        var decision = await DecideActiveAsync(subject, action, definition, clock.GetUtcNow(), ct).ConfigureAwait(false);
        if (decision is null) return false;
        await RecordAsync(subject.Character, decision.Debits, decision.At, ct).ConfigureAwait(false);
        return true;
    }

    public async ValueTask ApplyAsync(ContractSubject subject, ContractActionKey action, ContractConsumption decision,
        CancellationToken ct)
    {
        RequireWrite();
        if (decision.Subject != subject || decision.Action != action)
            throw new InvalidOperationException("Contract action or owner changed during settlement.");
        var current = await DecideAsync(subject, action, decision.At, ct).ConfigureAwait(false);
        if (current is null || !current.Debits.SequenceEqual(decision.Debits))
            throw new InvalidOperationException("Contract quota changed during settlement.");
        await RecordAsync(subject.Character, decision.Debits, decision.At, ct).ConfigureAwait(false);
    }

    public async ValueTask OnPurchasedAsync(ContractSubject subject, IEnumerable<PremiumServiceType> services,
        CancellationToken ct)
    {
        RequireWrite();
        var at = clock.GetUtcNow();
        var changes = ImmutableArray.CreateBuilder<ContractDebit>();
        foreach (var service in services.Distinct())
        {
            if (!contracts.ByExpiry.TryGetValue((int)service, out var definition) || definition.Actions.IsDefaultOrEmpty) continue;
            foreach (var action in definition.Actions)
            {
                if (action.OnPurchase is not { } renew) continue;
                var facts = await ReadCountersAsync(subject.Character, action, at, ct).ConfigureAwait(false);
                foreach (var change in renew(rules, facts))
                {
                    var fact = facts.SingleOrDefault(x => x.Usage.Key == change.Key);
                    if (fact is null || fact.Row != change.Expected || fact.Row?.LastConsumedAt > at
                        || change.Next is < 0 or > byte.MaxValue || changes.Any(x => x.Key == change.Key))
                        throw new InvalidOperationException($"Invalid renewal for {definition.Id.Value}/{action.Id.Value}.");
                    changes.Add(change);
                }
            }
        }
        await RecordAsync(subject.Character, changes.ToImmutable(), at, ct).ConfigureAwait(false);
    }

    private void RequireWrite()
    {
        if (transactions.Current is not { IsReadOnly: false })
            throw new InvalidOperationException("Contract usage requires a write transaction.");
    }

    private async ValueTask RecordAsync(CharacterId character, ImmutableArray<ContractDebit> changes,
        DateTimeOffset at, CancellationToken ct)
    {
        if (changes.IsEmpty) return;
        await events.DirectAsync(new PremiumUsageRecorded(character,
            [.. changes.Select(x => new PremiumUsageUpdate(x.Key, x.Expected, x.Next, at))]), ct).ConfigureAwait(false);
    }
}
