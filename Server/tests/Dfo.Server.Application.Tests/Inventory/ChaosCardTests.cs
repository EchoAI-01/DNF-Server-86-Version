using System.Buffers.Binary;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.UseStackable;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class ChaosCardTests
{
    private sealed class CardLog : ILogger<ItemUseEffectDomainService>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? error,
            Func<TState, Exception?, string> format)
        {
            if (level == LogLevel.Warning) Warnings.Add(format(state, error));
        }
    }

    private static async Task SeedMaterials(ShopFixture shop, params (int Item, int Count)[] costs)
    {
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = ((DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>()).Begin();
            foreach (var (item, count) in costs)
                await shop.PutShared(item, count);
            await tx.CommitAsync(default);
        });
    }

    private static ValueTask Send(ShopFixture shop, ushort sequence, short slot, int item)
    {
        var body = new byte[11];
        BinaryPrimitives.WriteInt16LittleEndian(body, slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), item);
        return EffectRequestTransport.SendRaw(shop, new(1, 0x002C, 0, sequence), body);
    }

    [PvfTheory]
    [InlineData(1143, 3037, 1)]
    [InlineData(1144, 3036, 1)]
    [InlineData(1145, 3035, 1)]
    [InlineData(1146, 3033, 1)]
    [InlineData(1147, 3036, 1)]
    [InlineData(1198, 3037, 10)]
    public async Task Permanent_card_spends_declared_cubes_once_and_blocks_other_cards(int id, int cube, int count)
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        var other = id == 1146 ? 1145 : 1146;
        await shop.Seed(4, id, 1);
        await shop.Seed(5, other, 1);
        await SeedMaterials(shop, (cube, count + 2), (3034, 1), (id == 1146 ? 3035 : 3033, 2));
        await Send(shop, 1, 4, id);
        Assert.Null(Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>()).ErrorCode);
        Assert.Equal(1, shop.Count(id));
        Assert.Equal(2, shop.SharedCount(cube));
        Assert.Equal(id == 1143 ? 0 : 1, shop.SharedCount(3034));
        var updates = shop.Sender.Messages.OfType<InventoryDeltaMessage>().SelectMany(x => x.Items).ToList();
        Assert.Contains(updates, x => x.Core.ItemId == cube && x.Core.Value == 2);
        if (id == 1143)
            Assert.Contains(updates, x => x.SlotIndex == 355 && x.Core.ItemId == -1);
        Assert.Equal(1, shop.Scalar($"SELECT COUNT(*) FROM character_consumable_cooldowns WHERE is_shared=1 AND cooldown_key=101 AND item_id={id}"));
        var rules = shop.Services.GetRequiredService<IItemUseEffectRuleService>();
        var rule = await rules.OrdinaryUseRuleAsync(id, default);
        Assert.NotNull(rule);
        Assert.Equal(new ItemCooldownPolicy(ItemCooldownKey.ForGroup(101), ItemCooldownScope.Persistent,
            TimeSpan.FromHours(1)), rules.CooldownFor(id, rule));
        await Send(shop, 1, 4, id);
        Assert.Equal(2, shop.SharedCount(cube));
        await Send(shop, 2, 5, other);
        Assert.NotNull(shop.Sender.Messages.OfType<UseStackableResponse>().Last().ErrorCode);
        Assert.Equal(2, shop.SharedCount(id == 1146 ? 3035 : 3033));
        Assert.Equal(1, shop.Count(other));
    }

    [PvfTheory]
    [InlineData(1143, 1)]
    [InlineData(1198, 9)]
    [InlineData(1198, 0)]
    public async Task Missing_material_keeps_all_balances_and_still_starts_cooldown(int id, int available)
    {
        var log = new CardLog();
        using var fixture = new CeraShopFixture(useArchive: true, configure: services =>
            services.AddSingleton<ILogger<ItemUseEffectDomainService>>(log));
        var shop = fixture.Host;
        await shop.Seed(4, id, 1);
        await SeedMaterials(shop, (3037, available), (3034, 0));
        await Send(shop, 1, 4, id);
        Assert.Null(Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>()).ErrorCode);
        var warning = Assert.Single(log.Warnings);
        Assert.Contains($"Summon card {id}", warning);
        Assert.Contains("3037x", warning);
        await Send(shop, 1, 4, id);
        Assert.Single(log.Warnings);
        Assert.Equal(available, shop.SharedCount(3037));
        Assert.Equal(0, shop.SharedCount(3034));
        Assert.Equal(1, shop.Count(id));
        Assert.Equal(1, shop.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns WHERE is_shared=1 AND cooldown_key=101"));
    }

    [PvfFact]
    public async Task Cooldown_write_failure_rolls_back_both_materials()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        await shop.Seed(4, 1143, 1);
        await SeedMaterials(shop, (3037, 2), (3034, 1));
        shop.Sql("CREATE TRIGGER reject_card BEFORE INSERT ON character_consumable_cooldowns BEGIN SELECT RAISE(ABORT, 'forced failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(async () => await Send(shop, 1, 4, 1143));
        Assert.Equal(2, shop.SharedCount(3037));
        Assert.Equal(1, shop.SharedCount(3034));
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns"));
        Assert.Empty(shop.Sender.Messages.OfType<UseStackableResponse>());
    }

    [PvfFact]
    public async Task Other_consume_item_templates_do_not_gain_ordinary_use()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var rules = fixture.Host.Services.GetRequiredService<IItemUseEffectRuleService>();
        Assert.Null(await rules.OrdinaryUseRuleAsync(1148, default));
        Assert.Null(await rules.OrdinaryUseRuleAsync(80002, default));
    }
}
