using System.Collections.Immutable;
using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Achievements;
using Dfo.Server.Application.Administration;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.PlayerPortal;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Administration;

/// <summary>
/// What one mail may carry of one item: the item's own carry limit, tightened by its per-item rule. A positive cap
/// binds a GM's official mail and a player's own mail alike; a cap of zero refuses only the player's claim.
/// </summary>
public sealed class GmMailGrantLimitTests
{
    private static readonly ItemPlacement Pile = new(2, 1000, new(BusinessInventorySpace.Consumable, 0, 47));
    /// <summary>What the placement rule service reports for an account-shared material: one pile with no practical limit.</summary>
    private static readonly ItemPlacement SharedMaterial = new(11, int.MaxValue, new(BusinessInventorySpace.SharedMaterial, 0, 3));
    /// <summary>Equipment takes a slot per piece; the archive may declare a stack limit of one for it, which bounds a slot and not a mail.</summary>
    private static readonly ItemPlacement Equipment = new(1, 1, new(BusinessInventorySpace.CarriedEquipment, 0, 55)) { WorldClass = ItemWorldClass.Equipment };

    private static GmMailRuleService Rules() => new(new FixedOpenings(), new FixedPlacements(), TestRequired.Absent<IItemEquipmentRuleService>(),
        new FixedCatalog(), new TitleBookRuleService(new FixedTitleBooks(), TestRequired.Absent<IPackageOpeningDefinitionSource>()));

    private static GmMailInput Input(params GmMailItem[] items) => new("title", "body", [1], items, 0);
    private static IReadOnlyList<PlayerPortalItemRule> RulesFor(params (int ItemId, int? MaxPerMail)[] rules) =>
        rules.Select(rule => new PlayerPortalItemRule(rule.ItemId, true, rule.MaxPerMail)).ToArray();

    [Fact]
    public async Task An_item_without_a_rule_grants_as_much_as_one_pile_of_it_holds()
    {
        var rules = Rules();
        Assert.Equal(1000, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3, 1000)), DateTimeOffset.UtcNow, [], MailGrantKind.OfficialGrant, default)).Snapshot.Count);
        // An account-shared material has no carry limit of its own, so nothing bounds the grant.
        Assert.Equal(int.MaxValue, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3037, int.MaxValue)), DateTimeOffset.UtcNow, [], MailGrantKind.OfficialGrant, default)).Snapshot.Count);
        var refusal = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3, 1001)), DateTimeOffset.UtcNow, [], MailGrantKind.OfficialGrant, default));
        Assert.Equal(GmMailRefusal.LimitExceeded, refusal.Reason);
        Assert.Equal("物品 3 单次最多发放 1000 个。", refusal.Message);
    }

    [Fact]
    public async Task A_cap_below_the_carry_limit_tightens_that_item_and_no_other()
    {
        var rules = Rules(); var itemRules = RulesFor((3, 10));
        Assert.Equal(10, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3, 10)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default)).Snapshot.Count);
        var refusal = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3, 11)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default));
        // The portal answers an over-cap mail as a limit rather than as an invalid request.
        Assert.Equal(GmMailRefusal.LimitExceeded, refusal.Reason);
        Assert.Equal("物品 3 单次最多发放 10 个。", refusal.Message);
        // An item the operator did not configure is untouched by a neighbour's cap.
        Assert.Equal(1000, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3033, 1000)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default)).Snapshot.Count);
    }

    [Fact]
    public async Task A_cap_above_the_carry_limit_still_stops_at_one_pile()
    {
        var rules = Rules(); var itemRules = RulesFor((3037, 5000), (3, 5000));
        Assert.Equal(5000, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3037, 5000)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default)).Snapshot.Count);
        var pile = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3, 5000)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default));
        Assert.Equal("物品 3 单次最多发放 1000 个。", pile.Message);
        var above = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3037, 5001)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default));
        Assert.Equal("物品 3037 单次最多发放 5000 个。", above.Message);
    }

    [Fact]
    public async Task A_cap_of_zero_refuses_a_players_claim_and_is_no_cap_for_a_GM()
    {
        var rules = Rules(); var itemRules = RulesFor((3, 0));
        foreach (var count in new[] { 1, 1000 })
        {
            var refusal = await Assert.ThrowsAsync<GmMailException>(async () => await
                rules.PrepareItemsAsync(Input(new GmMailItem(3, count)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.PlayerClaim, default));
            Assert.Equal(GmMailRefusal.Invalid, refusal.Reason);
            Assert.Equal("物品 3 已禁止自助领取。", refusal.Message);
        }
        // A forbidden item is refused on its own, so a mail that also carries an allowed item names the forbidden one.
        var mixed = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3033, 1), new GmMailItem(3, 1)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.PlayerClaim, default));
        Assert.Equal("物品 3 已禁止自助领取。", mixed.Message);
        // The same rule is no cap at all for a GM: the item's own carry limit is what answers, and it is not zero.
        Assert.Equal(1000, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(3, 1000)), DateTimeOffset.UtcNow,
            itemRules, MailGrantKind.OfficialGrant, default)).Snapshot.Count);
        var above = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(3, 1001)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default));
        Assert.Equal(GmMailRefusal.LimitExceeded, above.Reason);
        Assert.Equal("物品 3 单次最多发放 1000 个。", above.Message);
        // The portal reads the same number back, and the rule service is the only place that knows what it means.
        Assert.Equal(0, new PlayerPortalItemPolicy(false, true, true, true, true, false, itemRules).MaxPerMailFor(3));
    }

    [Fact]
    public async Task Equipment_keeps_one_attachment_a_piece_whatever_cap_its_rule_carries()
    {
        var rules = Rules(); var itemRules = RulesFor((27312, 50));
        // Equipment is not a pile, so the stack limit the archive declares for it never bounds how many pieces go out.
        Assert.Equal(10, Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(27312, 10)), DateTimeOffset.UtcNow, [], MailGrantKind.OfficialGrant, default)).Requested.Count);
        // One requested row stays one prepared row: the pieces are expanded into attachments when the mail is delivered.
        var prepared = Assert.Single(await rules.PrepareItemsAsync(Input(new GmMailItem(27312, 10)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default));
        Assert.Equal(1, prepared.Snapshot.Count);
        Assert.False(prepared.Snapshot.IsPile);
        var refusal = await Assert.ThrowsAsync<GmMailException>(async () => await
            rules.PrepareItemsAsync(Input(new GmMailItem(27312, 11)), DateTimeOffset.UtcNow, itemRules, MailGrantKind.OfficialGrant, default));
        Assert.Equal("每人最多 10 个展开物品附件。", refusal.Message);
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
