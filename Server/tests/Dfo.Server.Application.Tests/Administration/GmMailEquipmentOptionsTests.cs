using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public sealed class GmMailEquipmentOptionsTests
{
    // Normalize and PayloadHash are pure; the content dependencies are never touched.
    private static readonly GmMailRuleService Rules = new(null!, null!, null!, null!, null!);

    private static GmMailInput Input(params GmMailItem[] items) => new("title", "body", [1], items, 0);

    [Fact]
    public void Pre_extension_option_json_and_payload_hash_stay_byte_identical()
    {
        const string legacy = """{"Title":"title","Body":"body","RecipientIds":[1],"Items":[{"ItemId":27312,"Count":1,"Equipment":{"Seal":"unsealed","Growth":"reinforcement","Level":7,"AmplifyType":0}}],"Gold":0}""";
        var input = Rules.Normalize(Input(new GmMailItem(27312, 1, new("unsealed", "reinforcement", 7))), true);
        Assert.Equal(legacy, JsonSerializer.Serialize(input));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacy))), Rules.PayloadHash(input));
        var stored = JsonSerializer.Deserialize<GmMailInput>(legacy)!;
        Assert.Equal(Rules.PayloadHash(input), Rules.PayloadHash(Rules.Normalize(stored, true)));
    }

    [Fact]
    public void Extended_options_serialize_only_when_set_and_highest_tier_is_the_default()
    {
        Assert.Equal("""{"Seal":"default","Growth":"none","Level":0,"AmplifyType":0,"Forge":3,"Socket":true,"Quality":0}""",
            JsonSerializer.Serialize(new ItemEquipmentOptions(Forge: 3, Socket: true, Quality: 0)));
        Assert.Null(Rules.Normalize(Input(new GmMailItem(27312, 1, new(Quality: 4))), true).Items[0].Equipment);
        Assert.Equal(2, Rules.Normalize(Input(new GmMailItem(27312, 1, new(Quality: 2))), true).Items[0].Equipment!.Quality);
        Assert.Equal(new ItemEquipmentOptions(Forge: 5), Rules.Normalize(Input(new GmMailItem(27312, 1, new(Forge: 5, Quality: 4))), true).Items[0].Equipment);
        var exception = Assert.Throws<GmMailException>(() => Rules.Normalize(Input(new GmMailItem(27312, 1, new(Quality: 4)), new GmMailItem(27312, 1)), true));
        Assert.Equal(GmMailRefusal.Invalid, exception.Reason);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(-1, 0)]
    [InlineData(null, -1)]
    [InlineData(null, 256)]
    public void Out_of_range_quality_or_forge_is_an_invalid_request(int? quality, int forge)
    {
        var exception = Assert.Throws<GmMailException>(() => Rules.Normalize(Input(new GmMailItem(27312, 1, new(Forge: forge, Quality: quality))), true));
        Assert.Equal(GmMailRefusal.Invalid, exception.Reason);
    }

    [Fact]
    public void Each_tier_maps_to_its_fixed_A21_attribute_seed()
    {
        Assert.Equal([999999993, 999999996, 999999999, 999999995, 999999998], Enumerable.Range(0, 5).Select(EquipmentQualitySeeds.FixedFor));
        Assert.All(Enumerable.Range(0, 5), tier => Assert.True(EquipmentQualitySeeds.IsFixed(EquipmentQualitySeeds.FixedFor(tier))));
        Assert.Throws<ArgumentOutOfRangeException>(() => EquipmentQualitySeeds.FixedFor(5));
    }

    [Fact]
    public void Socket_class_names_shared_or_mixed_layouts()
    {
        Assert.Equal("C", ItemEquipmentRuleService.SocketClass([4, 4]));
        Assert.Equal("A/B", ItemEquipmentRuleService.SocketClass([1, 2]));
        Assert.Equal("S", ItemEquipmentRuleService.SocketClass([16]));
        Assert.Null(ItemEquipmentRuleService.SocketClass(ImmutableArray<ushort>.Empty));
    }

    [Trait("Category", "Unit")]
    [Fact]
    public async Task Achievement_titles_are_excluded_from_mail_catalog_and_rejected_by_prepare_while_free_titles_stay_allowed()
    {
        var titleBooks = new TitleBookRuleService(new FixedTitleBooks(), TestRequired.Absent<IPackageOpeningDefinitionSource>());
        var mailRules = new GmMailRuleService(null!, null!, null!, null!, titleBooks);
        var placement = new ItemPlacement(1, 1, new(BusinessInventorySpace.CarriedEquipment, 0, 55)) { WorldClass = ItemWorldClass.Equipment };

        ItemCatalogDefinition TitleDef(int id, string name) => new(
            new(id, name, "equipment", "title name", 1, 2),
            new(id, placement, 0, false, [], null, true),
            placement);

        Assert.False(mailRules.Allows(TitleDef(26698, "破碎的心")));
        Assert.True(mailRules.Allows(TitleDef(26132, "(旧) 怪兽猎杀者")));

        var refusal = await Assert.ThrowsAsync<GmMailException>(async () =>
            await mailRules.PrepareItemsAsync(Input(new GmMailItem(26698, 1)), DateTimeOffset.UtcNow, [], MailGrantKind.OfficialGrant, default));
        Assert.Equal(GmMailRefusal.Invalid, refusal.Reason);
        Assert.Contains("成就称号", refusal.Message, StringComparison.Ordinal);
    }

    private sealed class FixedTitleBooks : ITitleBookDefinitionSource
    {
        public IReadOnlyList<TitleBookCategoryDefinition> Load() =>
        [
            new(1, 170, [new(1, 100, 0, 6589, [26698])]),
            new(4, 100, [new(4, 10, 1, -1, [-1])]),
        ];
    }

    [Trait("Category", "Unit")]
    [Fact]
    public async Task Daily_delete_only_items_are_allowed_with_computed_expiration_while_period_and_absolute_expiration_stay_rejected()
    {
        var now = new DateTimeOffset(2026, 12, 20, 4, 0, 0, TimeSpan.FromHours(8));
        var nextReset = checked((int)new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds());
        var dailyPlacement = new ItemPlacement(2, 10, new(BusinessInventorySpace.Consumable, 0, 47))
            { Lifetime = new(0, 0, DailyDelete: true) };
        var periodPlacement = new ItemPlacement(2, 10, new(BusinessInventorySpace.Consumable, 0, 47))
            { Lifetime = new(0, 7, DailyDelete: true) };
        var absolutePlacement = new ItemPlacement(2, 10, new(BusinessInventorySpace.Consumable, 0, 47))
            { Lifetime = new(nextReset + 86400, 0, DailyDelete: true) };

        var dailyReward = new OpeningRewardItemDefinition(10147358, dailyPlacement, 0, false, [], null, true);
        var periodReward = new OpeningRewardItemDefinition(10147359, periodPlacement, 0, false, [], null, true, DefaultPeriodDays: 7);
        var absoluteReward = new OpeningRewardItemDefinition(10147360, absolutePlacement, 0, false, [], null, true, AbsoluteExpiration: nextReset + 86400);

        var placements = new FixedPlacements(new()
        {
            [10147358] = dailyPlacement,
            [10147359] = periodPlacement,
            [10147360] = absolutePlacement,
        });
        var openings = new FixedOpenings(new()
        {
            [10147358] = (dailyReward, nextReset),
            [10147359] = (periodReward, nextReset),
            [10147360] = (absoluteReward, nextReset),
        });
        var catalog = new FixedCatalog(new() { [10147358] = "乔安发行的船票" });
        var titleBooks = new TitleBookRuleService(new FixedTitleBooks(), TestRequired.Absent<IPackageOpeningDefinitionSource>());
        var mailRules = new GmMailRuleService(openings, placements, TestRequired.Absent<IItemEquipmentRuleService>(), catalog, titleBooks);

        ItemCatalogDefinition CatalogDef(OpeningRewardItemDefinition reward) => new(
            new(reward.ItemId, "测试道具", "consumable", null, 25, 2), reward, reward.Placement);

        Assert.True(mailRules.Allows(CatalogDef(dailyReward)));
        Assert.False(mailRules.Allows(CatalogDef(periodReward)));
        Assert.False(mailRules.Allows(CatalogDef(absoluteReward)));

        var prepared = Assert.Single(await mailRules.PrepareItemsAsync(Input(new GmMailItem(10147358, 3)), now, [], MailGrantKind.OfficialGrant, default));
        Assert.Equal(10147358, prepared.Snapshot.ItemId);
        Assert.Equal(3, prepared.Snapshot.Count);
        Assert.Equal(nextReset, prepared.Snapshot.ExpireTime);
        Assert.Equal("乔安发行的船票", prepared.Preview.Name);

        foreach (var rejectedId in new[] { 10147359, 10147360 })
        {
            var refusal = await Assert.ThrowsAsync<GmMailException>(async () =>
                await mailRules.PrepareItemsAsync(Input(new GmMailItem(rejectedId, 1)), now, [], MailGrantKind.OfficialGrant, default));
            Assert.Equal(GmMailRefusal.Invalid, refusal.Reason);
        }
    }

    private sealed class FixedPlacements(Dictionary<int, ItemPlacement> map) : IItemPlacementRuleService
    {
        public ValueTask<ItemPlacement?> PlacementForAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(map.GetValueOrDefault(itemId));
        public ValueTask<BusinessSlot?> WornSlotForAsync(int itemId, CancellationToken cancellationToken) => ValueTask.FromResult<BusinessSlot?>(null);
        public ValueTask<ItemWorldClass> ClassifyAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(map.TryGetValue(itemId, out var p) ? p.WorldClass : ItemWorldClass.Interchangeable);
        public ValueTask<bool> IsEquipmentAsync(int itemId, CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }

    private sealed class FixedOpenings(Dictionary<int, (OpeningRewardItemDefinition Item, int Expiration)> map) : IPackageOpeningRuleService
    {
        public ValueTask<OpeningPackageDefinition> DefinitionAsync(int itemId, OpeningPackageKind kind, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ImmutableArray<OpeningReward> Roll(OpeningPackageDefinition definition, OpeningDraw draw, int seed) => throw new NotSupportedException();
        public ValueTask<ImmutableArray<OpeningReward>> ExpandAsync(IReadOnlyList<OpeningReward> rewards, int job, int seed, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<ImmutableArray<OpeningPreparedGrant>> PrepareAsync(IReadOnlyList<OpeningReward> rewards, DateTimeOffset now, CancellationToken cancellationToken) =>
            ValueTask.FromResult(rewards.Select(r => new OpeningPreparedGrant(r, map[r.ItemId].Item, map[r.ItemId].Expiration, null)).ToImmutableArray());
        public int AdvanceLuck(int value) => throw new NotSupportedException();
        public bool LuckBonus(int value) => throw new NotSupportedException();
        public ImmutableArray<OpeningRoomRequirement> RoomBeforeDrawing(OpeningPackageDefinition definition) => throw new NotSupportedException();
    }

    private sealed class FixedCatalog(Dictionary<int, string> names) : IItemCatalogRuleService
    {
        public ValueTask<IReadOnlyList<ItemCatalogEntry>> CandidatesAsync(ItemCatalogFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<ItemCatalogDefinition> DefinitionAsync(int itemId, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<ItemCatalogDetails> DetailsAsync(ItemCatalogDefinition definition, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<string?> ItemNameAsync(int itemId, CancellationToken ct) => ValueTask.FromResult(names.GetValueOrDefault(itemId));
    }
}
