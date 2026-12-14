using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Tests.Inventory;

[Trait("Category", "Unit")]
public sealed class EquipmentRepairRuleServiceTests
{
    private const int RepairableWeapon = 3000;
    private const int NonDurableAccessory = 100310669;
    private const int NonDurableWithUnusedPrice = 100330454;
    private const int DurableWithoutPrice = 400360005;

    [Fact]
    public async Task Non_durable_items_are_zero_cost_no_ops_while_durable_items_without_price_stay_unrepairable()
    {
        var service = new EquipmentRepairRuleService(new StubDefinitions(), new StubItemUses());
        var rule = await service.PrepareAsync(default);
        Assert.NotNull(rule);

        var weapon = await rule.QuoteAsync(Snapshot(RepairableWeapon, 0), default);
        Assert.Equal(new EquipmentRepairQuote(113, 45, true), weapon);
        Assert.Equal((ushort)45, await service.AutoRepairDurabilityAsync(Snapshot(RepairableWeapon, 0), default));

        foreach (var itemId in new[] { NonDurableAccessory, NonDurableWithUnusedPrice })
        {
            var quote = await rule.QuoteAsync(Snapshot(itemId, 0), default);
            Assert.Equal(new EquipmentRepairQuote(0, 0, false), quote);
            Assert.Equal((ushort)0, await service.AutoRepairDurabilityAsync(Snapshot(itemId, 0), default));
        }

        Assert.Null(await rule.QuoteAsync(Snapshot(DurableWithoutPrice, 80), default));
        Assert.Null(await service.AutoRepairDurabilityAsync(Snapshot(DurableWithoutPrice, 0), default));
        Assert.Null(await rule.QuoteAsync(Snapshot(RepairableWeapon, 46), default));
        Assert.Null(await service.AutoRepairDurabilityAsync(Snapshot(RepairableWeapon, 46), default));
    }

    private static ItemSnapshot Snapshot(int itemId, ushort durability) =>
        new() { ItemId = itemId, Durability = durability };

    private sealed class StubDefinitions : IEquipmentRepairDefinitionSource
    {
        public ValueTask<EquipmentRepairDefinition?> GetAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult<EquipmentRepairDefinition?>(itemId switch
            {
                RepairableWeapon => new(1680, 3, 45),
                NonDurableAccessory => new(0, 7, 0),
                NonDurableWithUnusedPrice => new(53760, 56, 0),
                DurableWithoutPrice => new(0, 20, 100),
                _ => null,
            });

        public ValueTask<(float CostRate, IReadOnlyList<float> UpgradeRates)?> RatesAsync(CancellationToken ct) =>
            ValueTask.FromResult<(float, IReadOnlyList<float>)?>((0.08415f, [1f, 2f]));
    }

    private sealed class StubItemUses : IItemUseRuleService
    {
        public ValueTask<ItemUseRule?> RuleForAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ItemUseRule?>(null);

        public ItemCooldownPolicy? CooldownFor(int itemId, ItemUseRule rule, bool useSessionCooldown = false) => null;

        public ItemUsability Judge(ItemUseRule rule, ItemUseCandidate candidate) => ItemUsability.Allowed;
    }
}
