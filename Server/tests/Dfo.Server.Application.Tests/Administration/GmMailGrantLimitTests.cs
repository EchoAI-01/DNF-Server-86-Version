using System.Collections.Immutable;
using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Achievements;
using Dfo.Server.Application.Administration;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Administration;

/// <summary>The single-grant ceiling of one item: the shared default, the configured ceiling, and the stack limit that bounds both.</summary>
public sealed class GmMailGrantLimitTests
{
    private static readonly ItemPlacement Pile = new(2, 1000, new(BusinessInventorySpace.Consumable, 0, 47));
    /// <summary>What the placement rule service reports for an account-shared material: one pile with no practical limit.</summary>
    private static readonly ItemPlacement SharedMaterial = new(11, int.MaxValue, new(BusinessInventorySpace.SharedMaterial, 0, 3));
    /// <summary>Equipment declares no stack limit in the archive, so the shared ceiling and the attachment count are what bound it.</summary>
    private static readonly ItemPlacement Equipment = new(1, 0, new(BusinessInventorySpace.CarriedEquipment, 0, 55)) { WorldClass = ItemWorldClass.Equipment };

    private static GmMailRuleService Rules() => new(new FixedOpenings(), new FixedPlacements(), TestRequired.Absent<IItemEquipmentRuleService>(),
        new FixedCatalog(), new TitleBookRuleService(new FixedTitleBooks(), TestRequired.Absent<IPackageOpeningDefinitionSource>()));

    private static GmMailInput Input(params GmMailItem[] items) => new("title", "body", [1], items, 0);
    private static GmMailGrantSettings Limits(params (int ItemId, int Maximum)[] limits) =>
        new(limits.Select(limit => new GmMailGrantLimit(limit.ItemId, limit.Maximum)).ToArray());

    [Fact]
    public async Task An_item_without_a_configured_ceiling_keeps_the_shared_ceiling_whatever_its_stack_limit()
    {
        var rules = Rules();
        Assert.Equal(1000, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3, 1000)), DateTimeOffset.UtcNow, GmMailGrantSettings.Empty, default)).Snapshot.Count);
        Assert.Equal(1000, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3037, 1000)), DateTimeOffset.UtcNow, GmMailGrantSettings.Empty, default)).Snapshot.Count);
        foreach (var itemId in new[] { 3, 3037 })
        {
            var refusal = await Assert.ThrowsAsync<GmMailException>(async () => await
                rules.PrepareItemsAsync(Input(new GmMailItem(itemId, 1001)), DateTimeOffset.UtcNow, GmMailGrantSettings.Empty, default));
            Assert.Equal(GmMailRefusal.Invalid, refusal.Reason);
            Assert.Equal($"物品 {itemId} 单次最多发放 1000 个。", refusal.Message);
        }
    }

    [Fact]
    public async Task A_configured_ceiling_below_the_shared_one_limits_that_item_and_no_other()
    {
        var rules = Rules(); var limits = Limits((3, 10));
        Assert.Equal(10, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3, 10)), DateTimeOffset.UtcNow, limits, default)).Snapshot.Count);
        var refusal = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3, 11)), DateTimeOffset.UtcNow, limits, default));
        Assert.Equal(GmMailRefusal.Invalid, refusal.Reason);
        Assert.Equal("物品 3 单次最多发放 10 个。", refusal.Message);
        // An item the operator did not configure is untouched by a neighbour's ceiling.
        Assert.Equal(1000, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3033, 1000)), DateTimeOffset.UtcNow, limits, default)).Snapshot.Count);
    }

    [Fact]
    public async Task A_configured_ceiling_above_the_shared_one_widens_the_grant_only_as_far_as_one_pile_allows()
    {
        var rules = Rules(); var limits = Limits((3037, 5000), (3, 5000));
        var shared = Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3037, 5000)), DateTimeOffset.UtcNow, limits, default));
        Assert.Equal(5000, shared.Snapshot.Count);
        Assert.True(shared.Snapshot.IsPile);
        var pile = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3, 5000)), DateTimeOffset.UtcNow, limits, default));
        Assert.Equal("物品 3 单次最多发放 1000 个。", pile.Message);
        var above = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3037, 5001)), DateTimeOffset.UtcNow, limits, default));
        Assert.Equal("物品 3037 单次最多发放 5000 个。", above.Message);
    }

    [Fact]
    public async Task Equipment_still_takes_one_attachment_a_piece_whatever_ceiling_is_configured()
    {
        var rules = Rules(); var limits = Limits((27312, 50));
        // One requested row stays one prepared row: the pieces are expanded into attachments when the mail is delivered.
        var prepared = Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(27312, 10)), DateTimeOffset.UtcNow, limits, default));
        Assert.Equal(1, prepared.Snapshot.Count);
        Assert.False(prepared.Snapshot.IsPile);
        var refusal = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(27312, 11)), DateTimeOffset.UtcNow, limits, default));
        Assert.Equal("每人最多 10 个展开物品附件。", refusal.Message);
    }

    [Fact]
    public async Task The_report_resolves_each_ceiling_against_its_item_and_says_so_when_the_item_cannot_be_granted()
    {
        var reports = await Rules().DescribeGrantLimitsAsync(Limits((3, 5000), (3037, 10), (27312, 50), (424242, 7)), default);
        Assert.Equal([(3, 5000, 1000, false), (3037, 10, 10, false), (27312, 50, 50, true), (424242, 7, 0, false)],
            reports.Select(report => (report.ItemId, report.MaximumCount, report.EffectiveMaximumCount, report.Equipment)).ToArray());
    }

    [Fact]
    public void Normalizing_orders_the_ceilings_and_refuses_what_cannot_be_stored()
    {
        var rules = Rules();
        Assert.Equal([3, 3037], rules.NormalizeGrantSettings(Limits((3037, 1), (3, 2))).Limits.Select(limit => limit.ItemId).ToArray());
        foreach (var settings in new[]
        {
            Limits((3, 1), (3, 2)), Limits((0, 1)), Limits((3, 0)), Limits((3, GmMailLimits.MaximumConfiguredGrant + 1)),
            new GmMailGrantSettings(Enumerable.Range(1, GmMailLimits.MaximumGrantLimits + 1).Select(id => new GmMailGrantLimit(id, 1)).ToArray()),
            null!,
        })
        {
            var refusal = Assert.Throws<GmMailException>(() => rules.NormalizeGrantSettings(settings));
            Assert.Equal(GmMailRefusal.Invalid, refusal.Reason);
        }
        Assert.Equal(GmMailLimits.MaximumConfiguredGrant,
            rules.NormalizeGrantSettings(Limits((3, GmMailLimits.MaximumConfiguredGrant))).Limits[0].MaximumCount);
        Assert.Null(GmMailGrantSettings.Empty.ConfiguredMaximum(3));
        Assert.Equal(10, Limits((3, 10)).ConfiguredMaximum(3));
    }

    private sealed class FixedTitleBooks : ITitleBookDefinitionSource
    {
        public IReadOnlyList<TitleBookCategoryDefinition> Load() => [];
    }

    private sealed class FixedPlacements : IItemPlacementRuleService
    {
        private static readonly Dictionary<int, ItemPlacement> Map = new()
        {
            [3] = Pile, [3033] = Pile, [3037] = SharedMaterial, [27312] = Equipment,
        };

        public ValueTask<ItemPlacement?> PlacementForAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Map.GetValueOrDefault(itemId));
        public ValueTask<BusinessSlot?> WornSlotForAsync(int itemId, CancellationToken cancellationToken) => ValueTask.FromResult<BusinessSlot?>(null);
        public ValueTask<ItemWorldClass> ClassifyAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Map.TryGetValue(itemId, out var placement) ? placement.WorldClass : ItemWorldClass.Interchangeable);
        public ValueTask<bool> IsEquipmentAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Map.GetValueOrDefault(itemId)?.WorldClass == ItemWorldClass.Equipment);
    }

    private sealed class FixedOpenings : IPackageOpeningRuleService
    {
        public ValueTask<ImmutableArray<OpeningPreparedGrant>> PrepareAsync(IReadOnlyList<OpeningReward> rewards, DateTimeOffset now, CancellationToken cancellationToken) =>
            ValueTask.FromResult(rewards.Select(reward =>
            {
                var placement = reward.ItemId switch
                {
                    3 or 3033 => Pile, 3037 => SharedMaterial, 27312 => Equipment,
                    _ => throw new InvalidOperationException($"No prepared reward for item {reward.ItemId}."),
                };
                return new OpeningPreparedGrant(reward, new OpeningRewardItemDefinition(reward.ItemId, placement, 0, false, [], null, true), 0, null);
            }).ToImmutableArray());
        public ValueTask<OpeningPackageDefinition> DefinitionAsync(int itemId, OpeningPackageKind kind, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ImmutableArray<OpeningReward> Roll(OpeningPackageDefinition definition, OpeningDraw draw, int seed) => throw new NotSupportedException();
        public ValueTask<ImmutableArray<OpeningReward>> ExpandAsync(IReadOnlyList<OpeningReward> rewards, int job, int seed, CancellationToken cancellationToken) => throw new NotSupportedException();
        public int AdvanceLuck(int value) => throw new NotSupportedException();
        public bool LuckBonus(int value) => throw new NotSupportedException();
        public ImmutableArray<OpeningRoomRequirement> RoomBeforeDrawing(OpeningPackageDefinition definition) => throw new NotSupportedException();
    }

    private sealed class FixedCatalog : IItemCatalogRuleService
    {
        public ValueTask<IReadOnlyList<ItemCatalogEntry>> CandidatesAsync(ItemCatalogFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<ItemCatalogDefinition> DefinitionAsync(int itemId, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<ItemCatalogDetails> DetailsAsync(ItemCatalogDefinition definition, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<string?> ItemNameAsync(int itemId, CancellationToken ct) => ValueTask.FromResult<string?>(null);
    }
}
