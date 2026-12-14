using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Benefits;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class PotionBuffDomainService(IPotionBuffTable table, IDomainTransactionAccessor transactions,
    OnlineCharacterRuntimeDomainService online, IItemUseRuleService rules) : IPotionBuffDomainService
{
    public bool HasActive(SelectedSessionIdentity session, CountedPotionKind kind) =>
        online.BenefitsOf(session)?.Read(transactions.Current).Effects<CountedPotion>()
            .Any(effect => effect.Definition.Kind == kind) == true;

    internal ClearPotion? ClearOf(CharacterId id) =>
        online.BenefitsOf(id)?.Read(transactions.Current).Effects<ClearPotion>().SingleOrDefault();

    internal BossPotion? BossOf(CharacterId id) =>
        online.BenefitsOf(id)?.Read(transactions.Current).Effects<BossPotion>().SingleOrDefault();

    public PotionCharge? ConsumeClearPotion(SelectedSessionIdentity session, int dungeonLevel)
    {
        if (online.BenefitsOf(session) is not { } benefits || transactions.Current is not { } tx) return null;
        var snapshot = benefits.Read(tx);
        if (snapshot.Effects<ClearPotion>().SingleOrDefault() is not { } potion
            || !potion.Definition.Applies(dungeonLevel)) return null;
        var uses = snapshot.Active.Single(entry => entry.Benefit.Effects.Contains(potion)).Benefit.RemainingUses;
        return uses is > 0 && benefits.TryConsume<ClearPotion>(tx)
            ? new(potion.Definition.BuffId, uses.Value - 1) : null;
    }

    public int? ConsumeBossPotion(SelectedSessionIdentity session, Guid instance)
    {
        if (online.BenefitsOf(session) is not { } benefits || transactions.Current is not { } tx
            || benefits.Read(tx).Effects<BossPotion>().SingleOrDefault() is not { } active
            || active.Instance != instance) return null;
        return benefits.TryConsume<BossPotion>(tx) ? active.Definition.BuffId : null;
    }

    public int? ConsumeForClear(SelectedSessionIdentity session)
    {
        if (online.BenefitsOf(session) is not { } benefits || transactions.Current is not { } tx
            || OneMatchBuff.From(benefits.Read(tx)) is not { } active) return null;
        return benefits.TryConsume<OneMatchBuff>(tx) ? active.BuffId : null;
    }

    internal OneMatchBuff? MatchOf(CharacterId character) => online.BenefitsOf(character) is { } benefits
        ? OneMatchBuff.From(benefits.Read(transactions.Current)) : null;

    internal sealed record ActivePotion(PotionBuffRow Row, int Amount);

    internal async ValueTask<IReadOnlyList<ActivePotion>> ActiveAsync(CharacterId character, DateTimeOffset at, CancellationToken ct)
    {
        var rows = await table.ReadAsync(character, ct).ConfigureAwait(false);
        if (rows.Count == 0) return [];
        if (transactions.Current is { IsReadOnly: false } && rows.Any(row => row.ExpiresAt <= at))
            await table.PruneAsync(character, at, ct).ConfigureAwait(false);
        var active = new List<ActivePotion>();
        foreach (var row in rows)
        {
            if (row.ExpiresAt <= at) continue;
            var rule = await rules.RuleForAsync(row.ItemId, ct).ConfigureAwait(false);
            if (rule?.PotionBuff is { } definition && definition.Kind == row.Kind &&
                definition.Options.FirstOrDefault(option => option.BuffId == row.BuffId) is { } grade)
                active.Add(new(row, grade.Amount));
        }
        return active;
    }

    public async ValueTask<IReadOnlyList<int>> RestoreAsync(SelectedSessionIdentity session, DateTimeOffset at, CancellationToken ct)
    {
        var rows = await ActiveAsync(session.CharacterId, at, ct).ConfigureAwait(false);
        Track(session, rows.Select(p => p.Row).ToArray());
        return rows.Select(p => p.Row.BuffId).ToArray();
    }

    public void Track(SelectedSessionIdentity session, IReadOnlyList<PotionBuffRow> rows) =>
        online.TrackPotionBuffs(session, rows);

    public IReadOnlyList<int> TakeExpired(SelectedSessionIdentity session, DateTimeOffset at) =>
        online.TakeExpiredPotionBuffs(session, at);
}

internal sealed class PotionExperienceBenefits(PotionBuffDomainService potions)
    : IGameplayBenefitSource<DungeonExperienceBenefitContext>
{
    public async ValueTask<GameplayBenefitBatch> DescribeAsync(DungeonExperienceBenefitContext context,
        DateTimeOffset at, CancellationToken ct)
    {
        var occasion = context.Occasion;
        var scope = GameplayBenefitScope.For(occasion.Character);
        if (occasion.Event == ExperienceEvent.MonsterKill && potions.MatchOf(occasion.Character) is { } match)
            return new("event-potion", scope,
                [DungeonExperienceBenefits.Entry("hunter", "one-match potion", 502, occasion.Event,
                    match.HunterExperiencePercent / 100d, ExperienceBonusKind.Unlisted)]);
        if (occasion.Event != ExperienceEvent.DungeonClear) return new("event-potion", scope, []);
        var rows = await potions.ActiveAsync(occasion.Character, at, ct).ConfigureAwait(false);
        var bonus = rows.SingleOrDefault(potion => potion.Row.Kind == PotionBuffKind.ClearExperience);
        var grants = new List<GameplayBenefit>();
        if (bonus is not null)
            grants.Add(DungeonExperienceBenefits.Entry("clear", "event potion", 501, occasion.Event, bonus.Amount / 100d,
                ExperienceBonusKind.SpiritPotion, bonus.Row.ExpiresAt));
        if (occasion.ClearPotionLevel is { } level && potions.ClearOf(occasion.Character) is { } potion
            && potion.Definition.Applies(level))
            grants.Add(DungeonExperienceBenefits.Entry("historic-clear", "historic site potion", 503, occasion.Event,
                potion.Definition.Percent / 100d, ExperienceBonusKind.SpiritPotion));
        return new("event-potion", scope, [.. grants]);
    }
}

internal sealed class PotionReinforcementBenefits(PotionBuffDomainService potions)
    : IGameplayBenefitSource<SelectedSessionIdentity>
{
    public async ValueTask<GameplayBenefitBatch> DescribeAsync(SelectedSessionIdentity session, DateTimeOffset at, CancellationToken ct)
    {
        var rows = await potions.ActiveAsync(session.CharacterId, at, ct).ConfigureAwait(false);
        var bonus = rows.SingleOrDefault(potion => potion.Row.Kind == PotionBuffKind.Reinforcement);
        return new("event-potion", GameplayBenefitScope.For(session.CharacterId), bonus is null ? [] :
            [new GameplayBenefit("upgrade", "event potion", 0,
                EquipmentReinforcementChanceBenefit.Relative(bonus.Amount), EndsAt: bonus.Row.ExpiresAt)]);
    }
}
