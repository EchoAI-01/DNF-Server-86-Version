using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Settlement;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Protocol.Game.QuestClearCoupon;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed partial class StackableActionOpeningTests
{
    private static byte[] GrowthRequest(int slot = 2, int choice = 0)
    {
        var body = Convert.FromHexString("540000000000006A0000000200000000000000");
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(11), slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(15), choice);
        return body;
    }

    private const string PetUid = "SELECT core_uid FROM item_slots WHERE list_type=7 AND slot_index=2 AND owner_id=1";

    [PvfTheory]
    [InlineData(2683441, 100330534, 30, 0, 100330623)]
    [InlineData(2683441, 100330623, 40, 0, 100330624)]
    [InlineData(2683441, 100330624, 50, 0, 100330625)]
    [InlineData(2683441, 100330625, 50, 5, 100330650)]
    [InlineData(2683441, 100330626, 10, 0, 100330627)]
    [InlineData(2683441, 100330627, 10, 0, 100330628)]
    [InlineData(2683443, 100330630, 1, 2, 100330636)]
    [InlineData(2683444, 100330631, 1, 0, 100330656)]
    [InlineData(2683445, 100330631, 1, 0, 100330661)]
    public async Task Creature_growth_keeps_the_same_pet_and_spends_once(int material, int before, int cost, int choice, int after)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(84, material, cost);
        await host.SeedCore(2, StackableItemCore.Create(5, before, 501), InventoryContainerType.Pet);
        var uid = host.Scalar(PetUid);
        host.Sql($"UPDATE items SET creature_field04=82,creature_progress_value=123,creature_field_after_value=7,creature_text=X'4142' WHERE item_uid={uid}");
        var body = GrowthRequest(choice: choice);
        await Send(host, 1, body);
        AssertAck(host, 84, 106, true);
        var deltas = host.Sender.Messages.OfType<InventoryDeltaMessage>().ToArray();
        Assert.Equal(new[] { -1, after }, deltas.Where(x => x.ContainerType == InventoryContainerType.Pet)
            .Select(x => Assert.Single(x.Items).Core.ItemId));
        Assert.Equal(-1, Assert.Single(Assert.Single(deltas, x => x.ContainerType == InventoryContainerType.Main).Items).Core.ItemId);
        var refresh = Assert.Single(host.Sender.Messages.OfType<CreatureListUpdateMessage>());
        Assert.Equal(uid, Assert.Single(refresh.Pets).PetKey);
        Assert.Equal(0, host.Count(material));
        Assert.Equal(1, host.Count(after));
        Assert.Equal(uid, host.Scalar(PetUid));
        Assert.Equal(1, host.Scalar($"SELECT COUNT(*) FROM items WHERE item_uid={uid} AND creature_field04=82 AND creature_progress_value=123 AND creature_field_after_value=7 AND hex(creature_text)='4142'"));
        host.Sender.Messages.Clear();
        await Send(host, 1, body);
        Assert.DoesNotContain(host.Sender.Messages, message => message is QuestClearCouponResponse);
        Assert.Equal(1, host.Count(after));
    }

    [PvfTheory]
    [InlineData(2683441, 100330534, 29, 2, 0)]
    [InlineData(2683441, 100330534, 30, 3, 0)]
    [InlineData(2683441, 100330534, 30, 140, 0)]
    [InlineData(2683441, 100330534, 30, 2, 1)]
    [InlineData(2683441, 100330625, 50, 2, 0)]
    [InlineData(2683441, 100330625, 50, 2, 6)]
    [InlineData(2683441, 100330631, 10, 2, 0)]
    [InlineData(2683443, 100330631, 1, 2, 1)]
    [InlineData(2683445, 100330656, 1, 2, 0)]
    [InlineData(10003716, 100330804, 100, 2, 0)]
    public async Task Creature_growth_rejects_without_spending(int material, int pet, int count, int slot, int choice)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(84, material, count);
        await host.SeedCore(2, StackableItemCore.Create(5, pet, 501), InventoryContainerType.Pet);
        await Send(host, 1, GrowthRequest(slot, choice));
        AssertAck(host, 84, 106, false);
        Assert.Equal(count, host.Count(material));
        Assert.Equal(1, host.Count(pet));
    }

    [PvfFact]
    public async Task Creature_growth_replay_does_not_advance_a_second_stage_with_sufficient_ore()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(84, 2683441, 70);
        await host.SeedCore(2, StackableItemCore.Create(5, 100330534, 501), InventoryContainerType.Pet);
        await Send(host, 1, GrowthRequest());
        AssertAck(host, 84, 106, true);
        host.Sender.Messages.Clear();
        await Send(host, 1, GrowthRequest());
        Assert.Equal(40, host.Count(2683441));
        Assert.Equal(1, host.Count(100330623));
        host.Sender.Messages.Clear();
        await Send(host, 2, GrowthRequest());
        AssertAck(host, 84, 106, true);
        Assert.Equal(0, host.Count(2683441));
        Assert.Equal(1, host.Count(100330624));
    }

    [PvfFact]
    public async Task Creature_growth_rolls_back_pet_on_material_failure()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(84, 2683441, 30);
        await host.SeedCore(2, StackableItemCore.Create(5, 100330534, 501), InventoryContainerType.Pet);
        host.Sql("CREATE TRIGGER fail_ore BEFORE DELETE ON item_slots WHEN OLD.id=2683441 BEGIN SELECT RAISE(ABORT,'ore'); END;");
        await Send(host, 1, GrowthRequest());
        AssertAck(host, 84, 106, false);
        Assert.Equal(30, host.Count(2683441));
        Assert.Equal(1, host.Count(100330534));
    }

    [PvfFact]
    public async Task Creature_growth_reroll_spends_ten_and_stays_in_the_same_attribute_pool()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(84, 2683441, 11);
        await host.SeedCore(2, StackableItemCore.Create(5, 100330630, 501), InventoryContainerType.Pet);
        var uid = host.Scalar(PetUid);
        await Send(host, 1, GrowthRequest());
        AssertAck(host, 84, 106, true);
        Assert.Equal(1, host.Count(2683441));
        var output = host.Sender.Messages.OfType<InventoryDeltaMessage>()
            .Last(x => x.ContainerType == InventoryContainerType.Pet).Items.Single().Core.ItemId;
        Assert.InRange(output, 100330628, 100330631);
        Assert.Equal(uid, host.Scalar(PetUid));
        Assert.Equal(1, host.Count(output));
    }

    [PvfTheory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public async Task Creature_growth_refuses_locked_or_sealed_pets(byte locked, byte sealedFlag)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(84, 2683441, 30);
        await host.SeedCore(2, StackableItemCore.Create(5, 100330534, 501) with
            { EquipmentLockId = locked, SealFlag = sealedFlag }, InventoryContainerType.Pet);
        await Send(host, 1, GrowthRequest());
        AssertAck(host, 84, 106, false);
        Assert.Equal(30, host.Count(2683441));
        Assert.Equal(1, host.Count(100330534));
    }

    [PvfFact]
    public async Task Creature_growth_real_weight_boundaries_allow_downgrade_and_same_stage()
    {
        using var shop = CreateQuestFixture();
        var source = shop.Host.Services.GetRequiredService<ICreatureGrowthSource>();
        var rule = source.Find(1, 2683441, 100330630, CreatureGrowthKind.Reroll);
        Assert.NotNull(rule);
        Assert.Equal(10, rule.Cost);
        var action = await shop.Host.Services.GetRequiredService<IStackableActionDefinitionSource>().GetAsync(2683441, default);
        Assert.NotNull(action);
        var growth = shop.Host.Services.GetRequiredService<CreatureGrowthRuleService>();
        foreach (var seed in Enumerable.Range(0, 32))
            Assert.Equal((10, Pick(new Random(seed).Next(10000))), growth.Resolve(action, 2683441, 10, 100330630, 0, seed));

        int Pick(int roll) => CreatureGrowthRuleService.SelectTarget(rule, 100330630, 0, _ => roll);
        Assert.Equal(new[] { 100330628, 100330628, 100330629, 100330629, 100330630, 100330630, 100330631, 100330631 },
            new[] { 0, 1999, 2000, 3999, 4000, 7999, 8000, 9999 }.Select(Pick));
    }
}
