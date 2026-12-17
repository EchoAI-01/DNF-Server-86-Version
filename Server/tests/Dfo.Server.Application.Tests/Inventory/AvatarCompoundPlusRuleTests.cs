using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Tests.Inventory;

[Trait("Category", "Unit")]
public sealed class AvatarCompoundPlusRuleTests
{
    private const int KnightRecipeConverter = 490703713;
    private const int PlaceholderRecipeConverter = 10007246;
    private const int KnightRareHat = 413550024;
    private const int KnightRareCoat = 413500023;
    private const int KnightAdvancedHat = 413550010;
    private const int KnightNormalHat = 413550006;
    private const int KnightAdvancedCoat = 413500010;
    private const int KnightSkinAvatar = 413590001;
    private const int KnightAuroraAvatar = 413590002;
    private const int SwordmanRareHat = 101550582;
    private const int SwordmanAdvancedHat = 101550513;
    private const int GunnerRareHat = 104550591;
    private const int GunnerAdvancedHat = 104550510;
    private const int TemporaryKnightAdvancedHat = 413550999;

    private sealed class FakeContent : IAvatarCompoundDefinitionSource
    {
        private static readonly ItemJobRestriction KnightOnly = new(false, [QuestJobRequirement.Knight]);
        private static readonly ItemJobRestriction SwordmanOnly = new(false, [QuestJobRequirement.Swordman, QuestJobRequirement.DemonicSwordman]);
        private static readonly ItemJobRestriction GunnerOnly = new(false, [QuestJobRequirement.Gunner]);

        public ValueTask<AvatarCompoundDefinition?> ForJobAsync(byte job, CancellationToken ct) =>
            ValueTask.FromResult<AvatarCompoundDefinition?>(null);

        public ValueTask<AvatarConverterDefinition?> ConverterAsync(byte job, int itemId, CancellationToken ct) =>
            ValueTask.FromResult<AvatarConverterDefinition?>(itemId switch
            {
                KnightRecipeConverter => new AbsoluteBindCubeDefinition(itemId, 2,
                    new Dictionary<QuestJobRequirement, IReadOnlyDictionary<string, int>>
                    {
                        [QuestJobRequirement.Knight] = new Dictionary<string, int>
                        {
                            ["hat avatar"] = KnightRareHat,
                            ["coat avatar"] = KnightRareCoat,
                        },
                        [QuestJobRequirement.Gunner] = new Dictionary<string, int> { ["hat avatar"] = GunnerRareHat },
                    }),
                PlaceholderRecipeConverter => new AbsoluteBindCubeDefinition(itemId, 2,
                    new Dictionary<QuestJobRequirement, IReadOnlyDictionary<string, int>>
                    {
                        [QuestJobRequirement.Swordman] = new Dictionary<string, int> { ["hat avatar"] = SwordmanRareHat },
                        // Mirrors etc/chn_absolute_bind_cube.etc recipes 0-8 where [knight] carries the swordman placeholder.
                        [QuestJobRequirement.Knight] = new Dictionary<string, int> { ["hat avatar"] = SwordmanRareHat },
                    }),
                _ => null,
            });

        public ValueTask<AvatarCompoundItemDefinition?> ItemAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult<AvatarCompoundItemDefinition?>(itemId switch
            {
                KnightRareHat => new(itemId, "hat avatar", 3, [0, 1, 2, 3, 4], true, false) { Jobs = KnightOnly, MinimumLevel = 30 },
                KnightRareCoat => new(itemId, "coat avatar", 3, [0, 1, 2, 3], true, false) { Jobs = KnightOnly, MinimumLevel = 1 },
                KnightAdvancedHat => new(itemId, "hat avatar", 2, [0, 1], true, false) { Jobs = KnightOnly, MinimumLevel = 30 },
                KnightNormalHat => new(itemId, "hat avatar", 1, [0, 1], true, false) { Jobs = KnightOnly, MinimumLevel = 1 },
                KnightAdvancedCoat => new(itemId, "coat avatar", 2, [0, 1], true, false) { Jobs = KnightOnly, MinimumLevel = 30 },
                KnightSkinAvatar => new(itemId, "skin avatar", 2, [0], true, false) { Jobs = KnightOnly, MinimumLevel = 1 },
                KnightAuroraAvatar => new(itemId, "aurora avatar", 2, [0], true, false) { Jobs = KnightOnly, MinimumLevel = 1 },
                TemporaryKnightAdvancedHat => new(itemId, "hat avatar", 2, [0, 1], false, false) { Jobs = KnightOnly, MinimumLevel = 30 },
                SwordmanRareHat => new(itemId, "hat avatar", 3, [0, 1], true, false) { Jobs = SwordmanOnly, MinimumLevel = 30 },
                SwordmanAdvancedHat => new(itemId, "hat avatar", 2, [0, 1], true, false) { Jobs = SwordmanOnly, MinimumLevel = 30 },
                GunnerRareHat => new(itemId, "hat avatar", 3, [0, 1, 2], true, false) { Jobs = GunnerOnly, MinimumLevel = 30 },
                GunnerAdvancedHat => new(itemId, "hat avatar", 2, [0, 1], true, false) { Jobs = GunnerOnly, MinimumLevel = 30 },
                _ => null,
            });
    }

    private static AvatarCompoundPlusInput MakeInput(int targetId, int ingredientId, ushort ability = 1, int? replaceLastWith = null)
    {
        var list = Enumerable.Range(0, AvatarCompoundPlusInput.IngredientCount)
            .Select(i => new AvatarCompoundPlusIngredient(
                new(BusinessInventorySpace.Avatar, i),
                replaceLastWith is { } last && i == AvatarCompoundPlusInput.IngredientCount - 1 ? last : ingredientId))
            .ToImmutableArray();
        return new(new(BusinessInventorySpace.Consumable, 0), list, targetId, ability);
    }

    [Theory]
    [InlineData(12, 1, KnightRareHat, KnightAdvancedHat)]
    [InlineData(12, 29, KnightRareHat, KnightAdvancedHat)]
    [InlineData(12, 30, KnightRareHat, KnightAdvancedHat)]
    [InlineData(2, 29, GunnerRareHat, GunnerAdvancedHat)]
    [InlineData(2, 80, GunnerRareHat, GunnerAdvancedHat)]
    public async Task Bind_plus_allows_synthesis_regardless_of_avatar_wear_minimum_level(
        byte job, byte level, int targetId, int ingredientId)
    {
        var rules = new AvatarCompoundRuleService(new FakeContent());
        var plan = await rules.PlanPlusAsync(job, level, KnightRecipeConverter, MakeInput(targetId, ingredientId), default);

        Assert.Equal(AvatarCompoundRejection.None, plan.Rejection);
        Assert.Equal(1, plan.MaterialCount);
        var output = Assert.Single(plan.Outputs);
        Assert.Equal(targetId, output.ItemId);
        Assert.Equal((byte)1, output.Attribute);
    }

    [Fact]
    public async Task Knight_placeholder_target_in_legacy_recipe_is_rejected_by_target_job()
    {
        var rules = new AvatarCompoundRuleService(new FakeContent());
        var plan = await rules.PlanPlusAsync(12, 86, PlaceholderRecipeConverter,
            MakeInput(SwordmanRareHat, KnightAdvancedHat), default);

        Assert.Equal(AvatarCompoundRejection.InvalidChoice, plan.Rejection);
        Assert.Equal("TargetJobMismatch", plan.Detail);
    }

    [Theory]
    [InlineData(KnightRareHat, KnightAdvancedHat, KnightAdvancedCoat)]
    [InlineData(KnightRareCoat, KnightAdvancedHat, KnightAdvancedHat)]
    [InlineData(KnightRareCoat, KnightAdvancedHat, KnightAdvancedCoat)]
    public async Task Bind_plus_allows_mixed_compoundable_avatar_parts_for_any_recipe_target(
        int targetId, int mainIngredient, int mixedIngredient)
    {
        var rules = new AvatarCompoundRuleService(new FakeContent());
        var plan = await rules.PlanPlusAsync(12, 30, KnightRecipeConverter,
            MakeInput(targetId, mainIngredient, replaceLastWith: mixedIngredient), default);

        Assert.Equal(AvatarCompoundRejection.None, plan.Rejection);
        Assert.Equal(1, plan.MaterialCount);
        var output = Assert.Single(plan.Outputs);
        Assert.Equal(targetId, output.ItemId);
    }

    [Theory]
    [InlineData(12, KnightRareHat, KnightAdvancedHat, SwordmanAdvancedHat, AvatarCompoundRejection.InvalidAvatar, "IngredientJobMismatch")]
    [InlineData(12, KnightRareHat, KnightAdvancedHat, KnightNormalHat, AvatarCompoundRejection.InvalidAvatar, "IngredientGradeMismatch")]
    [InlineData(12, KnightRareHat, KnightAdvancedHat, KnightSkinAvatar, AvatarCompoundRejection.InvalidAvatar, "IngredientPartUnsupported")]
    [InlineData(12, KnightRareHat, KnightAdvancedHat, KnightAuroraAvatar, AvatarCompoundRejection.InvalidAvatar, "IngredientPartUnsupported")]
    [InlineData(12, KnightRareHat, KnightAdvancedHat, TemporaryKnightAdvancedHat, AvatarCompoundRejection.UnsupportedLifetime, "IngredientNotPermanent")]
    [InlineData(2, GunnerRareHat, GunnerAdvancedHat, KnightAdvancedHat, AvatarCompoundRejection.InvalidAvatar, "IngredientJobMismatch")]
    public async Task Bind_plus_rejects_invalid_ingredients_with_specific_detail(
        byte job, int targetId, int goodIngredient, int badIngredient,
        AvatarCompoundRejection expectedRejection, string expectedDetail)
    {
        var rules = new AvatarCompoundRuleService(new FakeContent());
        var plan = await rules.PlanPlusAsync(job, 30, KnightRecipeConverter,
            MakeInput(targetId, goodIngredient, replaceLastWith: badIngredient), default);

        Assert.Equal(expectedRejection, plan.Rejection);
        Assert.Equal(expectedDetail, plan.Detail);
    }

    [Fact]
    public async Task Bind_plus_rejects_invalid_target_ability_and_wrong_recipe_target()
    {
        var rules = new AvatarCompoundRuleService(new FakeContent());

        var badAbility = await rules.PlanPlusAsync(12, 30, KnightRecipeConverter,
            MakeInput(KnightRareHat, KnightAdvancedHat, ability: 99), default);
        Assert.Equal(AvatarCompoundRejection.InvalidChoice, badAbility.Rejection);
        Assert.Equal("TargetAbilityInvalid", badAbility.Detail);

        var wrongTarget = await rules.PlanPlusAsync(12, 30, KnightRecipeConverter,
            MakeInput(GunnerRareHat, KnightAdvancedHat), default);
        Assert.Equal(AvatarCompoundRejection.InvalidChoice, wrongTarget.Rejection);
        Assert.Equal("TargetJobMismatch", wrongTarget.Detail);
    }
}
