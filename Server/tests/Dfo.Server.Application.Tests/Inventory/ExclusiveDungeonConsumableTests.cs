using System.Buffers.Binary;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Protocol.Game.UseStackable;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class ExclusiveDungeonConsumableTests
{
    public static TheoryData<int, short> PlacementItems
    {
        get
        {
            var cases = new TheoryData<int, short>();
            int[] ids = [1073, 6020, 6044, 6045, 6046, 2749823, 2749824, 2749825, 2749826, 2749827,
                10002833, 10002834, 10003070, 10003071, 10003072, 10003073, 10003074, 10003075,
                10003076, 10003077, 10003078, 10003079, 10003084, 10003085, 10003796, 10003797,
                10003798, 10003799, 10003800, 10005322, 10005323, 10005324, 10005325, 10005326];
            foreach (var id in ids)
                cases.Add(id, id is 6046 or 10002834 ? (short)7 : (short)6);
            return cases;
        }
    }

    [PvfTheory]
    [InlineData(2683247, 5)]
    [InlineData(2683248, 5)]
    [InlineData(2749156, 6)]
    [InlineData(2749223, 6)]
    [InlineData(2749644, 6)]
    [InlineData(2749645, 6)]
    [InlineData(2749646, 6)]
    [InlineData(10002385, 6)]
    [InlineData(1015, 6)]
    [InlineData(10003029, 5)]
    [InlineData(2749693, 6)]
    [InlineData(7443, 6)]
    [InlineData(10002832, 6)]
    [MemberData(nameof(PlacementItems))]
    [InlineData(490000179, 7)]
    [InlineData(490002904, 5)]
    [InlineData(10002160, 4)]
    [InlineData(10002205, 4)]
    [InlineData(10002240, 4)]
    [InlineData(10002847, 4)]
    [InlineData(10003695, 4)]
    [InlineData(10003789, 4)]
    [InlineData(10004111, 5)]
    [InlineData(10004033, 4)]
    [InlineData(10004619, 5)]
    [InlineData(10005870, 5)]
    [InlineData(1055, 5)]
    [InlineData(1056, 5)]
    [InlineData(1057, 6)]
    [InlineData(1058, 6)]
    [InlineData(80001, 5)]
    [InlineData(1238, 6)]
    [InlineData(2600011, 7)]
    [InlineData(10008894, 6)]
    [InlineData(10008895, 6)]
    [InlineData(10008896, 6)]
    [InlineData(10008897, 6)]
    [InlineData(10008898, 7)]
    [InlineData(10002838, 8)]
    [InlineData(10002902, 6)]
    [InlineData(10002835, 8)]
    [InlineData(10002836, 118)]
    [InlineData(10002837, 6)]
    public async Task Client_gated_item_consumes_once_per_fresh_request_without_server_cooldown(int itemId, short slot)
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        await shop.Seed(slot, itemId, 2);
        ValueTask Send(ushort sequence, int requested) => SendUse(shop, slot, requested, sequence);

        // No dungeon run: map admission and the short cooldown belong to the client.
        await Send(1, itemId + 1);
        Assert.NotNull(Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>()).ErrorCode);
        Assert.Equal(2, shop.Count(itemId));
        await Send(2, itemId);
        Assert.Null(shop.Sender.Messages.OfType<UseStackableResponse>().Last().ErrorCode);
        Assert.Equal(1, shop.Count(itemId));
        await Send(2, itemId);
        Assert.Equal(1, shop.Count(itemId));
        await Send(3, itemId);
        Assert.Null(shop.Sender.Messages.OfType<UseStackableResponse>().Last().ErrorCode);
        Assert.Equal(0, shop.Count(itemId));
        await Send(4, itemId);
        Assert.NotNull(shop.Sender.Messages.OfType<UseStackableResponse>().Last().ErrorCode);
        Assert.Equal(0, shop.Count(itemId));
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns"));
    }

    [PvfTheory]
    [InlineData(39, true)]
    [InlineData(40, false)]
    public async Task Low_grade_damage_buff_respects_its_level_cap(byte level, bool allowed)
    {
        const int id = 10002159;
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        shop.SetLevel(level);
        await shop.Seed(4, id, 1);
        await SendUse(shop, 4, id, 1);
        Assert.Equal(allowed, Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>()).ErrorCode is null);
        Assert.Equal(allowed ? 0 : 1, shop.Count(id));
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns"));
    }

    internal static ValueTask SendUse(ShopFixture shop, short slot, int requested, ushort sequence)
    {
        var body = new byte[11];
        BinaryPrimitives.WriteInt16LittleEndian(body, slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), requested);
        return EffectRequestTransport.SendRaw(shop, new(1, 0x002C, 0, sequence), body);
    }

    [PvfFact]
    public async Task Consumable_monster_summons_keep_their_declared_cooldowns_only()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var rules = fixture.Host.Services.GetRequiredService<IItemUseEffectRuleService>();
        int[] ids = [1015, 1138, 1139, 1140, 7261, 7262, 7263, 7264, 7265, 7266, 7267, 7378, 7379, 7380,
            7381, 7382, 7383, 7384, 7443, 7444, 8037, 8038, 8039, 8456, 8457, 8458, 2680371, 2680372,
            2680373, 2749658, 2749693, 2749694, 2749695, 2749897, 2749898, 2749899, 10003029, 10003030,
            10003031, 10003095, 10003687, 10003688, 10003690, 10003908, 10004350, 10004791, 10005932,
            10015053, 10015054, 10015055, 10094730, 10096602, 10098007, 10099020, 10147792, 10151235,
            10157036, 490000046, 490001835, 490002410, 490002888, 490003283, 490700167];
        foreach (var id in ids)
        {
            var rule = await rules.OrdinaryUseRuleAsync(id, default);
            Assert.True(rule is { IsConsumedOnUse: true }, $"Missing consumable summon {id}");
            Assert.Empty(rule.ConsumeItems);
            if (id is not (10004350 or 10004791 or 10099020))
                Assert.Null(rules.CooldownFor(id, rule));
        }
        foreach (var id in new[] { 1125, 10002382, 2749171 })
            Assert.Null(await rules.OrdinaryUseRuleAsync(id, default));
    }

    [PvfTheory]
    [InlineData(2683868, 30)]
    [InlineData(10004350, 1200)]
    [InlineData(10004791, 60)]
    [InlineData(10099020, 60)]
    public async Task Persistent_item_cooldown_rejects_a_second_use_without_spending(int id, int minutes)
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var shop = fixture.Host;
        var rules = shop.Services.GetRequiredService<IItemUseEffectRuleService>();
        var rule = await rules.OrdinaryUseRuleAsync(id, default);
        Assert.NotNull(rule);
        Assert.Equal(new ItemCooldownPolicy(ItemCooldownKey.ForItem(id), ItemCooldownScope.Persistent,
            TimeSpan.FromMinutes(minutes)), rules.CooldownFor(id, rule));

        await shop.Seed(6, id, 2);
        await SendUse(shop, 6, id, 1);
        Assert.Null(Assert.Single(shop.Sender.Messages.OfType<UseStackableResponse>()).ErrorCode);
        Assert.Equal(1, shop.Count(id));
        Assert.Equal(1, shop.Scalar($"SELECT COUNT(*) FROM character_consumable_cooldowns WHERE item_id={id} AND is_shared=0 AND cooldown_key={id}"));
        await SendUse(shop, 6, id, 2);
        Assert.NotNull(shop.Sender.Messages.OfType<UseStackableResponse>().Last().ErrorCode);
        Assert.Equal(1, shop.Count(id));
    }

    [PvfFact]
    public async Task Exclusive_tag_is_not_generally_allowed_and_capture_tools_stay_closed()
    {
        using var fixture = new CeraShopFixture(useArchive: true);
        var rules = fixture.Host.Services.GetRequiredService<IItemUseEffectRuleService>();
        int[] otherItems = [10004325, 10004326, 10004327, 10004328, 10004329, 10004330, 6056, 6602, 5536, 2680813, 10015072];
        foreach (var id in otherItems)
            Assert.Null(await rules.OrdinaryUseRuleAsync(id, default));
    }
}
