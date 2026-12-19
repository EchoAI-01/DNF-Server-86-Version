using Dfo.Pvf.Tests.Support;
using Dfo.Pvf.Tokens;
using Dfo.Server.Infrastructure.Content;
using Dfo.Pvf.Schema;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfEquipmentEnchantContentSourceTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Unsupported_or_ambiguous_card_enchant_index_is_never_interpreted_as_zero()
    {
        static PvfSection Index(int value) =>
            new("[enchant index]", [new(PvfTokenKind.Int32, value)]);
        Assert.False(PvfEquipmentEnchantContentSource.HasSupportedEnchantIndex([]));
        Assert.False(PvfEquipmentEnchantContentSource.HasSupportedEnchantIndex([Index(0), Index(0)]));
        Assert.False(PvfEquipmentEnchantContentSource.HasSupportedEnchantIndex([Index(0), Index(1), Index(1)]));
        Assert.False(PvfEquipmentEnchantContentSource.HasSupportedEnchantIndex([Index(1)]));
        Assert.False(PvfEquipmentEnchantContentSource.HasSupportedEnchantIndex([Index(1), Index(2)]));
        Assert.True(PvfEquipmentEnchantContentSource.HasSupportedEnchantIndex([Index(0)]));
        Assert.True(PvfEquipmentEnchantContentSource.HasSupportedEnchantIndex([Index(0), Index(1)]));
        Assert.True(PvfEquipmentEnchantContentSource.HasSupportedEnchantIndex([Index(0), Index(1), Index(2), Index(3)]));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Allows_target_rarity_supports_rare_normal_and_rare_legacy_modifiers()
    {
        // common uncommon -> forbids 0/1, allows rare normal & rare legacy & unique+
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["common", "uncommon"], 0, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["common", "uncommon"], 1, false));
        Assert.True(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["common", "uncommon"], 2, false));
        Assert.True(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["common", "uncommon"], 2, true));
        Assert.True(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["common", "uncommon"], 3, false));

        // 骑士誓约: common uncommon rare normal -> forbids 0/1/rare-normal, allows rare-legacy & unique+
        string[] knightOath = ["common", "uncommon", "rare", "normal"];
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(knightOath, 0, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(knightOath, 1, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(knightOath, 2, false));
        Assert.True(PvfEquipmentEnchantContentSource.AllowsTargetRarity(knightOath, 2, true));
        Assert.True(PvfEquipmentEnchantContentSource.AllowsTargetRarity(knightOath, 3, false));
        Assert.True(PvfEquipmentEnchantContentSource.AllowsTargetRarity(knightOath, 4, false));

        // rare legacy -> forbids rare-legacy, allows rare-normal
        Assert.True(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["rare", "legacy"], 2, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["rare", "legacy"], 2, true));

        // bare rare or rare normal legacy -> forbids both rare-normal and rare-legacy
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["rare"], 2, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["rare"], 2, true));
        Assert.True(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["rare"], 3, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["rare", "normal", "legacy"], 2, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["rare", "normal", "legacy"], 2, true));

        // fail-closed on empty, unknown, standalone modifier, or missing target rarity
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity([], 3, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["normal"], 3, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["common", "legacy"], 3, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(["unknown"], 3, false));
        Assert.False(PvfEquipmentEnchantContentSource.AllowsTargetRarity(knightOath, null, false));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Declared_enchant_ranks_preserve_all_sections_and_reject_out_of_range_values()
    {
        static PvfSection Index(int value) => new("[enchant index]", [new(PvfTokenKind.Int32, value)]);
        Assert.Empty(PvfEquipmentEnchantContentSource.ReadDeclaredEnchantRanks([])!);
        Assert.Equal(new byte[] { 0, 1, 2 }, PvfEquipmentEnchantContentSource.ReadDeclaredEnchantRanks([Index(0), Index(1), Index(2)]));
        Assert.Null(PvfEquipmentEnchantContentSource.ReadDeclaredEnchantRanks([Index(0), Index(-1)]));
        Assert.Null(PvfEquipmentEnchantContentSource.ReadDeclaredEnchantRanks([Index(0), Index(256)]));
    }

    [SkippableFact]
    public async Task Monster_card_upgrade_and_expert_enchant_accept_the_same_declared_ranks()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEnchantContentSource(provider);
        var card = await source.GetCardAsync(3619, default);

        Assert.NotNull(card);
        Assert.Contains((byte)0, card.Ranks);
        Assert.Contains((byte)1, card.Ranks);
        foreach (var rank in card.Ranks)
            Assert.True(await source.ValidateExpertCardAsync(3619, rank, null, default));
        Assert.False(await source.ValidateExpertCardAsync(3619, byte.MaxValue, null, default));
        Assert.NotNull(await source.GetUpgradeDefinitionAsync(default));
    }

    [SkippableFact]
    public async Task A21_bead_resolves_its_card_and_rejects_an_incompatible_equipment_type()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEnchantContentSource(provider);

        var valid = await source.ResolveAsync(2600294, 101010437, default);
        Assert.NotNull(valid);
        Assert.Equal(3600, valid.CardItemId);
        Assert.Null(await source.ResolveAsync(2600294, 10018, default));
        Assert.Null(await source.ResolveAsync(3600, 101010437, default));
        Assert.Null(await source.ResolveAsync(2600294, int.MaxValue, default));
    }

    [SkippableFact]
    public async Task Bead_whose_card_omits_item_category_resolves_for_allowed_rarity_and_rejects_unable_use_rarity()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEnchantContentSource(provider);

        // 10008361 (神话之印宝珠) -> card 10008394 ([material expert job] 1, no [item category], [unable use rarity] common uncommon)
        var allowed = await source.ResolveAsync(10008361, 16016, default); // rare waist
        Assert.NotNull(allowed);
        Assert.Equal(10008394, allowed.CardItemId);

        Assert.Null(await source.ResolveAsync(10008361, 16026, default)); // common waist rejected by [unable use rarity]
        Assert.Null(await source.ResolveAsync(10008361, 10018, default)); // incompatible equipment type
    }

    [SkippableFact]
    public async Task Knight_oath_bead_allows_unique_and_rare_legacy_but_rejects_rare_normal()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEnchantContentSource(provider);

        // 490700572 (骑士誓约) -> card 490700570 ([unable use rarity] common uncommon rare normal, waist/shoes)
        Assert.Equal(490700570, (await source.ResolveAsync(490700572, 16052, default))?.CardItemId); // unique waist
        Assert.Equal(490700570, (await source.ResolveAsync(490700572, 16086, default))?.CardItemId); // rare legacy waist
        Assert.Equal(490700570, (await source.ResolveAsync(490700572, 18087, default))?.CardItemId); // rare legacy shoes
        Assert.Equal(490700570, (await source.ResolveAsync(490700572, 100330830, default))?.CardItemId); // rare [legacy event] waist

        Assert.Null(await source.ResolveAsync(490700572, 16016, default)); // rare non-legacy waist rejected
        Assert.Null(await source.ResolveAsync(490700572, 16026, default)); // common waist rejected
        Assert.Null(await source.ResolveAsync(490700572, 10025, default)); // incompatible slot (coat)
    }

    [SkippableFact]
    public async Task Multi_rank_ordinary_beads_resolve_rank_zero_card()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEnchantContentSource(provider);

        // 10094661 (烈焰石巨人莱斯宝珠) -> card 10094605 (ranks 0..5, weapon/coat/pants)
        Assert.Equal(10094605, (await source.ResolveAsync(10094661, 10025, default))?.CardItemId);
        Assert.Equal(10094605, (await source.ResolveAsync(10094661, 29023, default))?.CardItemId);
        Assert.Null(await source.ResolveAsync(10094661, 16052, default));

        // 10003367 ([活动] 混沌之奥兹玛的宝珠) -> card 3736 (ranks 0..10, weapon/coat/pants)
        Assert.Equal(3736, (await source.ResolveAsync(10003367, 10025, default))?.CardItemId);
    }

    [SkippableFact]
    public async Task Multi_card_random_pool_beads_expose_weighted_candidates_and_enforce_whitelist()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEnchantContentSource(provider);

        // 10007974 (晴空夏影宝珠): 100 entries across 5 cards (22/22/22/22/12), limited to 400330051..400330053
        var summer2015 = await source.ResolveAsync(10007974, 400330051, default);
        Assert.NotNull(summer2015);
        Assert.Equal(100, summer2015.CandidateCardItemIds.Count);
        Assert.Equal(22, summer2015.CandidateCardItemIds.Count(id => id == 10008001));
        Assert.Equal(22, summer2015.CandidateCardItemIds.Count(id => id == 10008002));
        Assert.Equal(22, summer2015.CandidateCardItemIds.Count(id => id == 10008003));
        Assert.Equal(22, summer2015.CandidateCardItemIds.Count(id => id == 10008004));
        Assert.Equal(12, summer2015.CandidateCardItemIds.Count(id => id == 10008005));
        Assert.Null(await source.ResolveAsync(10007974, 26002, default)); // non-whitelisted title

        // 490700191 (夏日盛晴狂欢称号宝珠): limited to 400330079..400330081
        var summer2016 = await source.ResolveAsync(490700191, 400330079, default);
        Assert.NotNull(summer2016);
        Assert.Equal(100, summer2016.CandidateCardItemIds.Count);
        Assert.Null(await source.ResolveAsync(490700191, 400330051, default));
    }

    [SkippableFact]
    public async Task Pet_beads_resolve_for_hatched_pets_enforce_whitelist_and_reject_eggs_and_equipment()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEnchantContentSource(provider);

        // 10008211 (灿烂的宠物宝珠) -> 10006230 (any hatched creature)
        Assert.Equal(10006230, (await source.ResolveAsync(10008211, 400990103, default))?.CardItemId);
        Assert.Equal(10006230, (await source.ResolveAsync(10008211, 63000, default))?.CardItemId);
        Assert.Null(await source.ResolveAsync(10008211, 63006, default)); // pet egg rejected
        Assert.Null(await source.ResolveAsync(10008211, 16052, default)); // ordinary equipment rejected

        // 10008581 (和氏之璧宝珠) -> 10008675 (limited to 400990103..400990105)
        Assert.Equal(10008675, (await source.ResolveAsync(10008581, 400990103, default))?.CardItemId);
        Assert.Equal(10008675, (await source.ResolveAsync(10008581, 400990104, default))?.CardItemId);
        Assert.Null(await source.ResolveAsync(10008581, 63000, default)); // non-whitelisted pet rejected
        Assert.Null(await source.ResolveAsync(10008581, 63006, default)); // egg rejected
    }

    [SkippableFact]
    public async Task Issue_88_categoryless_unique_beads_resolve_their_cards()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentEnchantContentSource(provider);

        Assert.Equal(2683417, (await source.ResolveAsync(2683397, 100342905, default))?.CardItemId); // 麒麟之传承 -> support
        Assert.Equal(2683417, (await source.ResolveAsync(2683397, 2747517, default))?.CardItemId);   // 麒麟之传承 -> magic stone
        Assert.Equal(10096569, (await source.ResolveAsync(10096574, 100342905, default))?.CardItemId); // 苍穹贵族号青玉 -> support
        Assert.Equal(10007182, (await source.ResolveAsync(10007113, 16052, default))?.CardItemId);     // 恶魔之灵魂 -> waist
        Assert.Equal(10007182, (await source.ResolveAsync(10007113, 18087, default))?.CardItemId);     // 恶魔之灵魂 -> shoes
    }
}
