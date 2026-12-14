using System.Buffers.Binary;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Protocol.Game.CharacterBuffs;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class AutoUseSpecialBuffTests
{
    [PvfFact]
    public async Task All_special_templates_queue_one_notification_each_without_an_inventory_item()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        int[] items = [2680813, .. Enumerable.Range(2680821, 10), 10002199, 10002928, .. Enumerable.Range(10003418, 6)];
        var rules = fixture.Host.Services.GetRequiredService<IItemUseEffectRuleService>();
        foreach (var item in items)
            Assert.Null(await rules.OrdinaryUseRuleAsync(item, default));
        var applied = await Grant(fixture, items);
        Assert.Equal(items, applied.Changes<AutoUseSpecialBuffQueued>().Select(change => change.ItemId));
        var messages = fixture.Host.Sender.Messages.OfType<AutoUseSpecialBuff>().ToArray();
        Assert.Equal(items, messages.Select(message => message.ItemId));
        foreach (var message in messages)
        {
            var frame = fixture.Encode(message);
            Assert.Equal(19, frame.Length);
            Assert.Equal(0, frame[0]);
            Assert.Equal(0x032D, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)));
            Assert.Equal(message.ItemId, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(15)));
            Assert.Equal(0, fixture.Host.Count(message.ItemId));
        }
        Assert.Equal(0, fixture.Host.Scalar("SELECT COUNT(*) FROM character_potion_buffs"));
        Assert.Equal(0, fixture.Host.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns"));
    }

    [PvfFact]
    public async Task Invalid_batch_offline_and_missing_connection_cannot_grant_or_consume()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        await shop.Seed(6, 10003418, 1);
        foreach (var invalid in new[] { 0, -1, int.MaxValue, 10008223 })
            await Assert.ThrowsAsync<InvalidOperationException>(() => Grant(fixture, [10003418, invalid]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Grant(fixture, [10003418], offline: true));
        Assert.Empty(shop.Sender.Messages.OfType<AutoUseSpecialBuff>());
        await Grant(fixture, [10003418]);
        shop.Sender.Outbound.Connections.AddOnFirstSight = false;
        shop.Sender.Outbound.Connections.Remove(shop.Connection.ConnectionId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Grant(fixture, [10003418]));
        Assert.Single(shop.Sender.Messages.OfType<AutoUseSpecialBuff>());
        Assert.Equal(1, shop.Count(10003418));
    }

    private static Task<ApplyEffectsResult> Grant(CeraShopFixture fixture, int[] items, bool offline = false) =>
        TestGameplay.RunAsync(fixture.Host.Services, async () =>
        {
            var shop = fixture.Host;
            var session = shop.Session;
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using var tx = scope.Begin();
            using var footprint = new TestEffectFootprints.Lease(new EffectFootprintOwner(
                session.AccountId, session.CharacterId, offline ? null : session));
            var result = await shop.Services.GetRequiredService<IApplyEffectsDomainService>().ApplyAsync(
                new(session.AccountId, session.CharacterId, shop.Clock.GetUtcNow(), footprint, offline ? null : session),
                items.Select(id => new GrantAutoUseSpecialBuffEffect(id)).ToArray(), default);
            await tx.CommitAsync(default);
            return result;
        });
}
