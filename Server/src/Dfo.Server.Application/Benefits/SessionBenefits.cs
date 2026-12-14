using System.Collections.Immutable;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Benefits;

internal sealed record PreventWeakness : IGameplayBenefitEffect;
internal sealed record SpiritPotionBonus(double Rate) : IGameplayBenefitEffect;

internal sealed record OneMatchBuff(int BuffId, int HunterExperiencePercent) : IGameplayBenefitEffect
{
    internal static OneMatchBuff? From(GameplayBenefitSnapshot snapshot) =>
        snapshot.Effects<OneMatchBuff>().SingleOrDefault();
}

internal abstract record CountedPotion(CountedPotionDefinition Definition) : IGameplayBenefitEffect;
internal sealed record ClearPotion(CountedPotionDefinition Grant) : CountedPotion(Grant);
internal sealed record BossPotion(CountedPotionDefinition Grant, Guid Instance) : CountedPotion(Grant);

internal static class PotionBenefits
{
    internal static SessionGrant Counted(CountedPotionDefinition definition)
    {
        CountedPotion effect = definition.Kind switch
        {
            CountedPotionKind.ClearExperience => new ClearPotion(definition),
            CountedPotionKind.BossEquipment => new BossPotion(definition, Guid.NewGuid()),
            _ => throw new ArgumentOutOfRangeException(nameof(definition))
        };
        return new(new GameplayBenefit($"historic-{definition.Kind}", "historic site potion", 503, effect)
            { RemainingUses = definition.Uses }, BenefitStacking.Reject);
    }

    internal static SessionGrant UntilClear(OneMatchBuffDefinition buff) =>
        new(new GameplayBenefit("one-match-potion", "one dungeon clear", 502,
            new OneMatchBuff(buff.BuffId, buff.HunterExperiencePercent)) { RemainingUses = 1 }, BenefitStacking.Replace);

    internal static SessionGrant Protection(TimeSpan duration) =>
        new(new("prevent-weakness", "prevent weakness", 0, new PreventWeakness()), BenefitStacking.Refresh, duration);

    internal static SessionGrant Experience(double rate, TimeSpan duration)
    {
        if (!double.IsFinite(rate) || rate <= 0) throw new ArgumentOutOfRangeException(nameof(rate));
        return new(new("spirit-potion", "spirit potion", 500, new SpiritPotionBonus(rate)), BenefitStacking.Replace, duration);
    }
}

/// <summary>Owned by one selected generation. A late commit can only change that detached generation.</summary>
internal sealed class SessionBenefits(CharacterId character, TimeProvider clock)
{
    private sealed record Instance(string Group, GameplayBenefit Value);
    private ImmutableList<Instance> committed = [];

    // Gameplay writes are serialized. Multiple operations in one transaction share their working set.
    private sealed class Pending(SessionBenefits owner) : ITransactionParticipant
    {
        internal ImmutableList<Instance> Items = owner.committed;
        public bool CommitCanFail => false;
        public ValueTask PrepareAsync(CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask RollbackAsync(CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask CommitAsync(CancellationToken ct)
        {
            owner.committed = Items;
            return ValueTask.CompletedTask;
        }
    }

    private static ImmutableList<Instance> Active(ImmutableList<Instance> items, DateTimeOffset now) =>
        items.RemoveAll(i => !i.Value.IsActiveAt(now));

    internal GameplayBenefitSnapshot Read(IDomainTransaction? transaction = null)
    {
        var now = clock.GetUtcNow();
        // Off-executor readers only filter. Cleanup is opportunistic, never a scheduled job.
        if (transaction is { IsReadOnly: false } || (transaction is null && GameplayJob.IsOnExecutor))
            GameplayWriteAssertion.Writing(nameof(SessionBenefits) + "." + nameof(Read));
        var staged = transaction is { IsReadOnly: false } ? Stage(transaction) : null;
        var current = staged?.Items ?? committed;
        var active = Active(current, now);
        if (staged is not null) staged.Items = active;
        else if (transaction is null && GameplayJob.IsOnExecutor && active != current)
            Interlocked.CompareExchange(ref committed, active, current);
        return new(now, [new("session", GameplayBenefitScope.For(character),
            [.. active.Select(i => i.Value)])]);
    }

    private Pending Stage(IDomainTransaction transaction) =>
        !transaction.IsReadOnly ? transaction.Enlist(this, () => new Pending(this))
            : throw new InvalidOperationException("Cannot change benefits in a read-only transaction.");

    internal bool Grant(SessionGrant grant, IDomainTransaction? transaction = null)
    {
        GameplayWriteAssertion.Writing(nameof(SessionBenefits) + "." + nameof(Grant));
        var now = clock.GetUtcNow();
        var value = grant.Benefit;
        var group = grant.Group ?? value.Key;
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        if (!Enum.IsDefined(grant.Stacking) || !value.IsActiveAt(now)
            || grant.Duration is { } duration && (duration <= TimeSpan.Zero || value.EndsAt.HasValue))
            throw new ArgumentException("Expected a currently valid benefit with one expiry policy.", nameof(grant));
        if (grant.Duration is { } term) value = value with { EndsAt = now.Add(term) };
        _ = new GameplayBenefitBatch("session", GameplayBenefitScope.For(character), value);
        var stage = transaction is null ? null : Stage(transaction);
        var items = Active(stage?.Items ?? committed, now);
        void Publish(ImmutableList<Instance> next)
        {
            if (stage is null) committed = next;
            else stage.Items = next;
        }
        Publish(items);
        var old = items.FirstOrDefault(i => i.Group == group);
        if (grant.Stacking == BenefitStacking.Stack)
        {
            value = value with { Key = $"{value.Key}/{Guid.NewGuid():N}" };
        }
        else if (old is not null)
        {
            switch (grant.Stacking)
            {
                case BenefitStacking.Reject: return false;
                case BenefitStacking.Replace: break;
                case BenefitStacking.Refresh:
                    value = old.Value with { EndsAt = value.EndsAt };
                    break;
                case BenefitStacking.Extend:
                    if (old.Value.EndsAt is not { } end || grant.Duration is not { } extra) return false;
                    value = old.Value with { EndsAt = end.Add(extra) };
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(grant));
            }
            items = items.RemoveAll(i => i.Group == group);
        }
        if (items.Any(i => i.Value.Key == value.Key)) return false;
        Publish(items.Add(new(group, value)));
        return true;
    }

    internal bool TryConsume<TEffect>(IDomainTransaction transaction) where TEffect : IGameplayBenefitEffect
    {
        GameplayWriteAssertion.Writing(nameof(SessionBenefits) + "." + nameof(TryConsume));
        var stage = Stage(transaction);
        var items = stage.Items = Active(stage.Items, clock.GetUtcNow());
        var match = items.Where(i => i.Value.RemainingUses > 0 && i.Value.Effects.OfType<TEffect>().Any())
            .OrderBy(i => i.Value.EndsAt ?? DateTimeOffset.MaxValue).FirstOrDefault();
        if (match is null) return false;
        stage.Items = match.Value.RemainingUses == 1 ? items.Remove(match) : items.Replace(match,
            match with { Value = match.Value with { RemainingUses = match.Value.RemainingUses - 1 } });
        return true;
    }
}
