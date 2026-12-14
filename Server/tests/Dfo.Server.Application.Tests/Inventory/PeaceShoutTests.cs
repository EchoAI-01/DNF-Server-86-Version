using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Pvp;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Protocol.Game.UseStackable;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class PeaceShoutTests
{
    private const int Item = 2600010;

    [Fact]
    public async Task Only_the_sender_and_actual_acceptor_receive_the_lock_and_party_members_see_253()
    {
        using var world = new Sessions.TownAdmissionCharacterizationWorld();
        var from = world.Join();
        var to = world.Join();
        var other = world.Join();
        var protection = world.Get<IStreetAssaultProtectionDomainService>();
        var invitations = world.Get<IStreetAssaultInvitationDomainService>();
        Assert.True(await world.InviteToAssault(from, to));
        Assert.Equal(ItemUsability.RecentStreetChallenge, world.Run(() => protection.CanUsePeaceShout(from)));
        Assert.Equal(ItemUsability.Allowed, world.Run(() => protection.CanUsePeaceShout(to)));
        Assert.True(await world.Commit(async () =>
        {
            var invitation = Assert.IsType<StreetAssaultInvitation>(invitations.Find(to));
            var accepted = await invitations.TryAcceptAsync(invitation, default);
            invitations.Close(invitation);
            return accepted;
        }));
        Assert.Equal(ItemUsability.RecentStreetChallenge, world.Run(() => protection.CanUsePeaceShout(to)));
        world.Party(from, other);
        var status = world.Run(() => protection.CanUsePeaceShout(other));
        Assert.Equal(ItemUsability.PartyStreetChallenge, status);
        Assert.Equal((byte)253, UseStackableHandler.ErrorCodeFor(GameUseStackableCommandHandler.StatusFor(status)));
    }

    [PvfFact]
    public async Task Peace_shout_replays_once_and_restores_only_until_its_absolute_expiry()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        shop.SetLevel(71);
        var service = shop.Services.GetRequiredService<IStreetAssaultProtectionDomainService>();
        var rule = await shop.Services.GetRequiredService<IItemUseEffectRuleService>().OrdinaryUseRuleAsync(Item, default);
        Assert.True(rule?.PreventsStreetAssault);
        await shop.Seed(5, Item, 2);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 5, Item, 1);
        Assert.Null(Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>()).ErrorCode);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 5, Item, 1);
        await ExclusiveDungeonConsumableTests.SendUse(shop, 5, Item, 2);
        Assert.Equal(UseStackableResponse.CurrentlyUnusable, shop.Sender.Messages.OfType<UseStackableResponse>().Last().ErrorCode);
        Assert.Equal(1, shop.Count(Item));
        var end = shop.Clock.GetUtcNow().AddMinutes(30).UtcTicks;
        foreach (var table in new[] { "character_timed_item_effects", "character_consumable_cooldowns" })
            Assert.Equal(1, shop.Scalar($"SELECT COUNT(*) FROM {table} WHERE item_id={Item} AND expires_at_utc_ticks={end}"));
        var containers = shop.Services.GetRequiredService<ICharacterContainerDomainService>();
        TestGameplay.Run(shop.Services, () => containers.Clear(shop.Session.CharacterId));
        shop.Select(2);
        TestGameplay.Run(shop.Services, () => containers.Clear(shop.Session.CharacterId));
        shop.Select(1);
        shop.Clock.Advance(TimeSpan.FromSeconds(1));
        var inventory = await shop.Services.GetRequiredService<ICharacterInventoryEntryDomainService>()
            .LoadAsync(shop.Session.AccountId, shop.Session.CharacterId, default);
        Assert.Equal(1799, Assert.Single(inventory.ItemValues.Effects, row => row.ItemId == Item).Value);
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            Assert.True(await service.IsProtectedAsync(shop.Session, default));
            shop.Clock.Advance(TimeSpan.FromSeconds(1799));
            Assert.False(await service.IsProtectedAsync(shop.Session, default));
        });
    }

    [PvfFact]
    public async Task Committed_challenge_blocks_use_for_ten_minutes_and_refreshes_without_consumption()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        shop.SetLevel(71);
        await shop.Seed(5, Item, 2);
        var service = shop.Services.GetRequiredService<IStreetAssaultProtectionDomainService>();
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using (var tx = scope.Begin())
                service.RecordChallenge(shop.Session);
            Assert.Equal(ItemUsability.Allowed, service.CanUsePeaceShout(shop.Session));
            for (var i = 0; i < 2; i++)
            {
                await using var tx = scope.Begin();
                service.RecordChallenge(shop.Session);
                await tx.CommitAsync(default);
                shop.Clock.Advance(TimeSpan.FromSeconds(599));
            }
        });
        await ExclusiveDungeonConsumableTests.SendUse(shop, 5, Item, 1);
        Assert.Equal((byte)250, Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>()).ErrorCode);
        Assert.Equal(2, shop.Count(Item));
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns"));
        shop.Clock.Advance(TimeSpan.FromSeconds(1));
        await ExclusiveDungeonConsumableTests.SendUse(shop, 5, Item, 2);
        Assert.Null(shop.Sender.Messages.OfType<UseStackableResponse>().Last().ErrorCode);
        Assert.Equal(1, shop.Count(Item));
    }
}
