using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Application.World;
using Dfo.Server.Protocol.Game.CharacterBuffs;
using Dfo.Server.Protocol.Game.UseStackable;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class PotionBuffTests
{
    [PvfFact]
    public async Task Capsule_and_potion_share_a_single_charge_which_ends_with_the_session()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        var services = shop.Services;
        var buffs = services.GetRequiredService<PotionBuffDomainService>();
        await shop.Seed(4, 10003676, 1);
        await shop.Seed(6, 10004519, 1);
        await EffectRequestTransport.SendRaw(shop, new(1, 0x0204, 0, 1),
            Convert.FromHexString("040000000000006F0000000000000000000000"));
        Assert.Equal(1023, Assert.Single(shop.Sender.Messages.OfType<CharacterBuffAdded>()).BuffId);
        shop.Sender.Messages.Clear();
        await ExclusiveDungeonConsumableTests.SendUse(shop, 6, 10004519, 2);
        Assert.Collection(shop.Sender.Messages.Where(x => x is CharacterBuffAdded or CharacterBuffRemoved),
            old => Assert.Equal(1023, Assert.IsType<CharacterBuffRemoved>(old).BuffId),
            next => Assert.Equal(1023, Assert.IsType<CharacterBuffAdded>(next).BuffId));
        TestGameplay.Run(services, () =>
        {
            Assert.Equal(10, buffs.MatchOf(shop.Session.CharacterId)?.HunterExperiencePercent);
            var runtime = services.GetRequiredService<Dfo.Server.Abstractions.Characters.IOnlineCharacterRuntimeDomainService>();
            Assert.True(runtime.EndExact(shop.Session));
            Assert.Null(buffs.MatchOf(shop.Session.CharacterId));
        });
    }

    [PvfFact]
    public async Task Fixed_buff_on_experience_potion_grants_kill_bonus_until_one_committed_clear()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        const int item = 10004519;
        var services = shop.Services;
        var rules = services.GetRequiredService<IItemUseEffectRuleService>();
        var rule = await rules.OrdinaryUseRuleAsync(item, default);
        Assert.Equal(new OneMatchBuffDefinition(1023, 10), rule?.OneMatchBuff);
        Assert.True(rule!.ExpBonusRate > 0);
        await shop.Seed(6, item, 2);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 6, item, 1);
        Assert.Equal(1023, Assert.Single(shop.Sender.Messages.OfType<CharacterBuffAdded>()).BuffId);
        Assert.Equal(1, shop.Count(item));
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_potion_buffs"));
        shop.Clock.Advance(TimeSpan.FromMinutes(6));
        await TestGameplay.RunAsync(services, async () =>
        {
            var potions = services.GetRequiredService<PotionBuffDomainService>();
            var source = new PotionExperienceBenefits(potions);
            var session = shop.Session;
            var at = shop.Clock.GetUtcNow();
            var scope = (DomainTransactionScope)services.GetRequiredService<IDomainTransactionAccessor>();
            var kill = new ExperienceOccasion(ExperienceEvent.MonsterKill, session.AccountId, session.CharacterId, 194);
            await using (var tx = scope.Begin())
            {
                var bonus = await source.DescribeAsync(new(kill, session.ListenerPort), at, default);
                var value = Assert.IsType<ExperienceBenefit>(Assert.Single(Assert.Single(bonus.Benefits).Effects));
                Assert.Equal(0.10, value.Modifier.Rate);
                Assert.Empty((await source.DescribeAsync(new(kill with { Event = ExperienceEvent.DungeonClear },
                    session.ListenerPort), at, default)).Benefits);
                Assert.Equal(1023, potions.ConsumeForClear(session));
                Assert.Null(potions.ConsumeForClear(session));
                // Rollback must return the charge.
            }
            await using (var tx = scope.Begin())
            {
                Assert.Equal(1023, potions.ConsumeForClear(session));
                await tx.CommitAsync(default);
            }
            Assert.Null(potions.MatchOf(session.CharacterId));
        });
    }

    [PvfTheory]
    [InlineData(10008219, 1090, 60, 30, 600)]
    [InlineData(10008220, 1097, 60, 30, 600)]
    [InlineData(10008221, 1100, 60, 30, 1800)]
    [InlineData(10008222, 1103, 30, 50, 1800)]
    [InlineData(10008223, 1106, 30, 40, 1800)]
    [InlineData(490000413, 1136, 100, 0, 600)]
    [InlineData(490002458, 1136, 100, 0, 600)]
    [InlineData(490003224, 1136, 100, 0, 600)]
    public async Task Real_potion_rolls_once_and_survives_replay_and_restore(int item, int first, int low, int mid, int seconds)
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        var services = shop.Services;
        var rule = await services.GetRequiredService<IItemUseEffectRuleService>().OrdinaryUseRuleAsync(item, default);
        var definition = Assert.IsType<PotionBuffDefinition>(rule?.PotionBuff);
        for (var roll = 0; roll < 100; roll++)
            Assert.Equal(first + (roll < low ? 0 : roll < low + mid ? 1 : 2), definition.Pick(roll).BuffId);
        await shop.Seed(6, item, 2);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 6, item, 1);
        Assert.Null(Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>()).ErrorCode);
        var added = Assert.Single(shop.Sender.Messages.OfType<CharacterBuffAdded>());
        Assert.Contains(added.BuffId, definition.Options.Select(option => option.BuffId));
        await ExclusiveDungeonConsumableTests.SendUse(shop, 6, item, 1);
        Assert.Equal(1, shop.Count(item));
        Assert.Equal(1, shop.Scalar("SELECT COUNT(*) FROM character_potion_buffs"));
        Assert.Equal(added.BuffId, shop.Scalar("SELECT buff_id FROM character_potion_buffs"));
        Assert.Equal(first == 1136 ? 1 : 0, shop.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns"));
        var at = shop.Clock.GetUtcNow();
        await TestGameplay.RunAsync(services, async () =>
        {
            var buffs = services.GetRequiredService<IPotionBuffDomainService>();
            var scope = (DomainTransactionScope)services.GetRequiredService<IDomainTransactionAccessor>();
            await using var tx = scope.Begin();
            var row = Assert.Single(await services.GetRequiredService<IPotionBuffTable>().ReadAsync(shop.Session.CharacterId, default));
            Assert.Equal(at.AddSeconds(seconds), row.ExpiresAt);
            Assert.Equal(added.BuffId, Assert.Single(await buffs.RestoreAsync(shop.Session, at.AddSeconds(1), default)));
            Assert.Empty(buffs.TakeExpired(shop.Session, row.ExpiresAt.AddTicks(-1)));
            Assert.Equal([added.BuffId], buffs.TakeExpired(shop.Session, row.ExpiresAt));
            Assert.Empty(buffs.TakeExpired(shop.Session, row.ExpiresAt));
            Assert.Empty(await buffs.RestoreAsync(shop.Session, row.ExpiresAt, default));
            await tx.CommitAsync(default);
        });
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_potion_buffs"));
    }

    [PvfFact]
    public async Task Reroll_removes_previous_grade_and_keeps_other_families()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        await shop.Seed(6, 10008222, 2);
        await shop.Seed(7, 10008220, 1);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 6, 10008222, 1);
        var first = Assert.Single(shop.Sender.Messages.OfType<CharacterBuffAdded>());
        await ExclusiveDungeonConsumableTests.SendUse(shop, 7, 10008220, 2);
        shop.Clock.Advance(TimeSpan.FromSeconds(8));
        await ExclusiveDungeonConsumableTests.SendUse(shop, 6, 10008222, 3);
        Assert.Equal(first.BuffId, Assert.Single(shop.Sender.Messages.OfType<CharacterBuffRemoved>()).BuffId);
        Assert.Equal(2, shop.Scalar("SELECT COUNT(*) FROM character_potion_buffs"));
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var potions = shop.Services.GetRequiredService<PotionBuffDomainService>();
            var source = new PotionExperienceBenefits(potions);
            var at = shop.Clock.GetUtcNow();
            var session = shop.Session;
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using var tx = scope.Begin();
            var clear = new ExperienceOccasion(ExperienceEvent.DungeonClear, session.AccountId, session.CharacterId, 194);
            var bonus = await source.DescribeAsync(new(clear, session.ListenerPort), at, default);
            var modifier = Assert.IsType<ExperienceBenefit>(Assert.Single(Assert.Single(bonus.Benefits).Effects)).Modifier;
            var chosen = shop.Sender.Messages.OfType<CharacterBuffAdded>().Last().BuffId;
            Assert.Equal(chosen switch { 1103 => 0.5, 1104 => 1.0, 1105 => 2.0, _ => throw new InvalidDataException() }, modifier.Rate);
            Assert.Empty((await source.DescribeAsync(new(clear with { Event = ExperienceEvent.MonsterKill }, session.ListenerPort),
                at, default)).Benefits);
            var chances = await new PotionReinforcementBenefits(potions).DescribeAsync(session, at, default);
            var effect = Assert.IsType<EquipmentReinforcementChanceBenefit>(Assert.Single(Assert.Single(chances.Benefits).Effects));
            Assert.Contains(effect.RelativePercent, new[] { 10, 20, 30 });
            Assert.Empty((await source.DescribeAsync(new(clear, session.ListenerPort), at.AddMinutes(30), default)).Benefits);
        });
        Assert.Equal(2, shop.Scalar("SELECT COUNT(*) FROM character_potion_buffs"));
    }

    [Theory]
    [InlineData(986000, 100, DropRarity.Rare)]
    [InlineData(986001, 100, DropRarity.Epic)]
    [InlineData(986001, 0, DropRarity.Rare)]
    [InlineData(979001, 200, DropRarity.Epic)]
    [InlineData(979000, 200, DropRarity.Rare)]
    public void Epic_bonus_expands_the_exact_grade_interval(int roll, int percent, DropRarity expected) =>
        Assert.Equal(expected, HellRewardRules.RarityFor(roll, [0, 599000, 993000, 993000, 1000000], percent));
}
