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

public sealed class HistoricPotionTests
{
    [PvfFact]
    public async Task All_native_mappings_resolve_with_their_own_grade_and_level_filter()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var rules = fixture.Host.Services.GetRequiredService<IItemUseEffectRuleService>();
        int[] rates = [1000, 500, 400, 300, 200, 100];
        foreach (var (first, buff, count) in new[] { (10092885, 231, 6), (10092891, 231, 6), (10157973, 231, 5),
                     (10092897, 237, 6), (10093365, 237, 6), (10157978, 238, 5) })
        for (int i = 0; i < count; i++)
        {
            var id = buff + i;
            var rule = await rules.OrdinaryUseRuleAsync(first + i, default);
            Assert.True(rule?.CountedPotion is not null, $"Missing potion {first + i}");
            Assert.Equal(id < 237
                ? new CountedPotionDefinition(id, CountedPotionKind.ClearExperience, 100, 5, 1, 85)
                : new CountedPotionDefinition(id, CountedPotionKind.BossEquipment, rates[id - 237], 1, 1, 85),
                rule.CountedPotion);
        }
    }

    [PvfFact]
    public async Task Separate_groups_reject_duplicates_and_only_spend_committed_matching_charges()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        shop.SetLevel(70);
        var services = shop.Services;
        await shop.Seed(6, 10092889, 2);
        await shop.Seed(7, 10092901, 1);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 6, 10092889, 1);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 7, 10092901, 2);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 6, 10092889, 3);
        Assert.Equal([(235, 5), (241, 1)], shop.Sender.Messages.OfType<CharacterBuffAdded>()
            .Select(x => (x.BuffId, x.State1)).ToArray());
        Assert.Equal(1, shop.Count(10092889));
        Assert.Equal(0, shop.Count(10092901));
        await TestGameplay.RunAsync(services, async () =>
        {
            var potions = services.GetRequiredService<PotionBuffDomainService>();
            var session = shop.Session;
            var scope = (DomainTransactionScope)services.GetRequiredService<IDomainTransactionAccessor>();
            var source = new PotionExperienceBenefits(potions);
            var clear = new ExperienceOccasion(ExperienceEvent.DungeonClear, session.AccountId, session.CharacterId, 194);
            await using (var tx = scope.Begin())
            {
                Assert.Empty((await source.DescribeAsync(new(clear, session.ListenerPort), shop.Clock.GetUtcNow(), default)).Benefits);
                var bonus = await source.DescribeAsync(new(clear with { ClearPotionLevel = 70 }, session.ListenerPort),
                    shop.Clock.GetUtcNow(), default);
                Assert.Equal(1d, Assert.IsType<ExperienceBenefit>(Assert.Single(Assert.Single(bonus.Benefits).Effects)).Modifier.Rate);
                Assert.Null(potions.ConsumeClearPotion(session, 86));
                Assert.Equal(4, potions.ConsumeClearPotion(session, 70)?.Remaining);
                Assert.Null(potions.ConsumeBossPotion(session, Guid.NewGuid()));
                Assert.Equal(241, potions.ConsumeBossPotion(session, potions.BossOf(session.CharacterId)!.Instance));
            }
            await using (var tx = scope.Begin())
            {
                var instance = potions.BossOf(session.CharacterId)!.Instance;
                Assert.Equal(241, potions.ConsumeBossPotion(session, instance));
                Assert.Null(potions.ConsumeBossPotion(session, instance));
                for (var left = 4; left >= 0; left--)
                    Assert.Equal(new PotionCharge(235, left), potions.ConsumeClearPotion(session, 70));
                Assert.Null(potions.ConsumeClearPotion(session, 70));
                await tx.CommitAsync(default);
            }
            Assert.Null(potions.ClearOf(session.CharacterId));
            Assert.Null(potions.BossOf(session.CharacterId));
        });
    }
}
