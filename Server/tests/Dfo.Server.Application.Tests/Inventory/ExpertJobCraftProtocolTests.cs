using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.ExpertJobs;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Application.ExpertJobs;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Tests.Quests;
using Dfo.Server.Data.ExpertJobs;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Persistence.Inventory;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class ExpertJobCraftProtocolTests
{
    private const ushort Craft = 0x00EE;
    private const int Recipe = 90001;
    private const int NextRecipe = 90002;
    private const int Material = 2000;
    private const int Product = 1000;

    [SkippableFact]
    public async Task Lowest_doll_extractor_rejects_unpurified_equipment_without_changing_inventory()
    {
        const ushort extract = 0x01A0;
        const int equipment = 100170123;
        const int lowestExtractor = 2600474;
        const int targetSlot = 9;
        const int extractorSlot = 87;

        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var fixture = new ShopFixture(services =>
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>());
        fixture.Sql($"INSERT INTO character_expert_job(character_id,expert_job_type) VALUES(1,{(byte)ExpertJobType.DollController})");
        await fixture.SeedCore(targetSlot, StackableItemCore.Create(1, equipment, 1234) with
        {
            Durability = 30,
            AmplifyType = 0x80,
        });
        await fixture.Seed(extractorSlot, lowestExtractor, 1);
        var original = fixture.StoredCore(targetSlot);

        byte[] request = [(byte)ExpertJobType.DollController, extractorSlot, 0, 0, targetSlot, 0];
        await EffectRequestTransport.SendRaw(fixture, new(1, extract, 0, EffectRequestTransport.FreshSequence(fixture)), request);

        var ack = fixture.Sender.Outbound.Frames.Single(frame =>
            frame[0] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) == extract);
        Assert.Equal(new byte[] { 0, 175 }, ack[15..]);
        Assert.Equal(original, fixture.StoredCore(targetSlot));
        Assert.Equal(1, fixture.Count(lowestExtractor));
        Assert.Equal(0, fixture.Count(2610044));
        Assert.Equal(0, fixture.Scalar("SELECT expert_job_exp FROM character_expert_job WHERE character_id=1"));
    }

    [Theory]
    [InlineData(ExpertJobType.Alchemist, 193)]
    [InlineData(ExpertJobType.DollController, 192)]
    public async Task Batch_craft_spends_each_attempt_and_persists_rewards_experience_and_new_recipe(ExpertJobType type, int skill)
    {
        using var fixture = new ShopFixture(questProtocol: true, configure: services =>
        {
            OpeningContent.RegisterMaterialReward(services);
            services.AddSingleton<IExpertJobDefinitionSource>(new CraftContent(type, skill));
            services.AddSingleton<IQuestContentRuleService>(new OrdinaryQuestEffectTests.Rules());
        });
        await fixture.Seed(65, Material, 5);
        var body = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(body, Recipe);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), 2);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(6), -1);

        await Send(fixture, body);
        Assert.Equal(0, LastAcknowledgement(fixture)[15]);
        Assert.Equal(5, fixture.Count(Material));
        Assert.Equal(0, fixture.Count(Product));
        Assert.Equal(100000, fixture.Gold);

        fixture.Sql($"""
            INSERT INTO character_condition(character_id,pc_room_state) VALUES(1,0);
            INSERT INTO character_pvp_record(character_id) VALUES(1);
            INSERT INTO character_pvp_skill_state(character_id) VALUES(1);
            INSERT INTO character_settings(character_id) VALUES(1);
            INSERT INTO character_expert_job(character_id,expert_job_type) VALUES(1,{(byte)type});
            INSERT INTO character_expert_job_recipes(character_id,recipe_id) VALUES(1,{Recipe});
            INSERT INTO character_skills(character_id,mode,page_index,slot,skill_id,level)
            VALUES(1,'pve',0,0,{skill},1);
            """);
        await Send(fixture, body);

        Assert.Equal(1, fixture.Count(Material));
        Assert.Equal(6, fixture.Count(Product));
        Assert.Equal(99950, fixture.Gold);
        var profession = fixture.Services.GetRequiredService<IExpertJobDomainService>().Get(fixture.Session.CharacterId);
        var state = await profession.GetStateAsync(default);
        Assert.Equal(6u, state.Experience);
        Assert.Equal(new[] { Recipe, NextRecipe }, state.LearnedRecipeIds);
        Assert.Equal(1, LastAcknowledgement(fixture)[15]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Bead_batch_roll_accumulates_successes_failures_and_experience_per_attempt()
    {
        var rules = new ExpertEnchantmentRuleService(new EquipmentEnchantRuleService(new BeadCompatibility(3619, 2600313, 0)));
        var partial = rules.RollBatch(new(50, new(3, 6)), 20, randomSeed: 42);
        Assert.Equal(20, partial.Successes + partial.Failures);
        Assert.InRange(partial.Successes, 1, 19);
        Assert.InRange(partial.ExperienceGain, partial.Successes * 3L, partial.Successes * 6L);

        var always = rules.RollBatch(new(100, new(4, 4)), 5, randomSeed: 7);
        Assert.Equal((5, 0, 20L), always);

        var never = rules.RollBatch(new(0, new(4, 4)), 5, randomSeed: 7);
        Assert.Equal((0, 5, 0L), never);
    }

    [Theory]
    [InlineData((ushort)1, 100)]
    [InlineData((ushort)3, 100)]
    [InlineData((ushort)3, 0)]
    public async Task Enchanter_bead_craft_handles_single_batch_and_failure_with_per_attempt_wire_count(
        ushort attempts, int successPercent)
    {
        const int recipeId = 10015129;
        const int cardId = 3619;
        const int beadId = 2600313;
        const int solventId = 3227;
        const int crystalId = 3166;
        const int soulEssenceId = 2610039;
        const short cardSlot = 233;

        using var fixture = new ShopFixture(questProtocol: true, configure: services =>
        {
            var opening = new OpeningContent();
            opening.Items[beadId] = new(beadId, new(2, 1000, new(BusinessInventorySpace.Consumable, 0, 7)), 0, false, [], null, true);
            services.AddSingleton<IPackageOpeningDefinitionSource>(opening);
            services.AddSingleton<IItemPlacementDefinitionSource>(opening);
            services.AddSingleton<IExpertJobDefinitionSource>(new EnchanterBeadContent(recipeId, cardId, beadId,
                [new(solventId, 5), new(crystalId, 20)], [new(soulEssenceId, 3)], successPercent));
            services.AddSingleton<IEquipmentEnchantContentSource>(new BeadCompatibility(cardId, beadId, 2));
            services.AddSingleton<IQuestContentRuleService>(new OrdinaryQuestEffectTests.Rules());
        });
        SeedEnchanter(fixture, recipeId);
        await fixture.SeedCore(cardSlot, StackableItemCore.Create(10, cardId, 5) with { EnchantUpgradeCount = 2 });
        await fixture.Seed(234, solventId, 20);
        await fixture.Seed(121, crystalId, 80);
        await fixture.Seed(235, soulEssenceId, 12);

        await Send(fixture, CraftBody(recipeId, attempts, cardSlot));

        var ack = LastAcknowledgement(fixture)[15..];
        var expectedSuccesses = successPercent == 100 ? attempts : 0;
        var expectedFailures = attempts - expectedSuccesses;
        Assert.Equal(19, ack.Length);
        Assert.Equal(1, ack[0]);
        Assert.Equal(1, ack[1]);
        Assert.Equal(beadId, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(2)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(6)));
        Assert.Equal(expectedSuccesses, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(10)));
        Assert.Equal(expectedFailures, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(14)));
        Assert.Equal(0, ack[18]);

        Assert.Equal(5 - attempts, fixture.Count(cardId));
        Assert.Equal(20 - 5 * attempts, fixture.Count(solventId));
        Assert.Equal(80 - 20 * attempts, fixture.Count(crystalId));
        Assert.Equal(12 - 3 * attempts, fixture.Count(soulEssenceId));
        Assert.Equal(expectedSuccesses, fixture.Count(beadId));
        if (expectedSuccesses > 0)
        {
            var beadSlot = fixture.Scalar(
                $"SELECT s.slot_index FROM item_slots s JOIN items i ON s.core_uid=i.item_uid " +
                $"WHERE s.owner_scope='character' AND s.owner_id=1 AND s.list_type=0 " +
                $"AND substr(hex(i.item_core),3,8)='{Convert.ToHexString(BitConverter.GetBytes(beadId))}'");
            var beadCore = InventoryItemCore.Decode(fixture.StoredCore(beadSlot));
            Assert.Equal(beadId, beadCore.ItemId);
            Assert.Equal((byte)2, beadCore.EnchantUpgradeCount);
        }

        var profession = fixture.Services.GetRequiredService<IExpertJobDomainService>().Get(fixture.Session.CharacterId);
        var state = await profession.GetStateAsync(default);
        Assert.Equal((uint)(expectedSuccesses * 3), state.Experience);
        if (expectedSuccesses >= 2)
            Assert.Equal(new[] { NextRecipe, recipeId }, state.LearnedRecipeIds);
        else
            Assert.Equal(new[] { recipeId }, state.LearnedRecipeIds);
    }

    [Theory]
    [InlineData(2, 12, 1000, 21)] // insufficient cards for 3 attempts
    [InlineData(5, 8, 1000, 21)]  // insufficient [bead item] soul essence for 3 attempts (needs 9)
    [InlineData(5, 12, 1, 4)]     // consumable destination only has 2 slots and stackLimit=1 -> cannot fit 3 beads
    public async Task Enchanter_batch_bead_craft_rejects_without_consuming_when_cards_materials_or_room_are_short(
        int cards, int soulEssences, int beadStackLimit, byte expectedError)
    {
        const int recipeId = 10015129;
        const int cardId = 3619;
        const int beadId = 2600313;
        const int solventId = 3227;
        const int crystalId = 3166;
        const int soulEssenceId = 2610039;
        const short cardSlot = 233;

        using var fixture = new ShopFixture(questProtocol: true, configure: services =>
        {
            var opening = new OpeningContent();
            opening.Items[beadId] = new(beadId, new(2, beadStackLimit, new(BusinessInventorySpace.Consumable, 0, 1)), 0, false, [], null, true);
            services.AddSingleton<IPackageOpeningDefinitionSource>(opening);
            services.AddSingleton<IItemPlacementDefinitionSource>(opening);
            services.AddSingleton<IExpertJobDefinitionSource>(new EnchanterBeadContent(recipeId, cardId, beadId,
                [new(solventId, 5), new(crystalId, 20)], [new(soulEssenceId, 3)], 100));
            services.AddSingleton<IEquipmentEnchantContentSource>(new BeadCompatibility(cardId, beadId, 0));
            services.AddSingleton<IQuestContentRuleService>(new OrdinaryQuestEffectTests.Rules());
        });
        SeedEnchanter(fixture, recipeId);
        await fixture.SeedCore(cardSlot, StackableItemCore.Create(10, cardId, cards));
        await fixture.Seed(234, solventId, 20);
        await fixture.Seed(121, crystalId, 80);
        await fixture.Seed(235, soulEssenceId, soulEssences);
        for (short quickSlot = 3; quickSlot <= 8; quickSlot++)
            await fixture.Seed(quickSlot, 9999, 1);

        await Send(fixture, CraftBody(recipeId, 3, cardSlot));

        Assert.Equal(new byte[] { 0, expectedError }, LastAcknowledgement(fixture)[15..]);
        Assert.Equal(cards, fixture.Count(cardId));
        Assert.Equal(20, fixture.Count(solventId));
        Assert.Equal(80, fixture.Count(crystalId));
        Assert.Equal(soulEssences, fixture.Count(soulEssenceId));
        Assert.Equal(0, fixture.Count(beadId));
    }

    [SkippableFact]
    public async Task Pvf_enchanter_batch_bead_craft_consumes_cards_input_and_bead_items_and_grants_beads()
    {
        const int recipeId = 10015129;
        const int cardId = 3619;
        const int beadId = 2600313;
        const int solventId = 3227;
        const int crystalId = 3166;
        const int soulEssenceId = 2610039;
        const short cardSlot = 233;

        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var fixture = new ShopFixture(questProtocol: true, configure: services =>
        {
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>();
            services.AddSingleton<IPackageOpeningDefinitionSource, PvfPackageOpeningDefinitionSource>();
            services.AddSingleton<IQuestContentRuleService>(new OrdinaryQuestEffectTests.Rules());
        });
        var enchanterDefinition = await fixture.Services.GetRequiredService<IExpertJobDefinitionSource>()
            .FindAsync(ExpertJobType.Enchanter, default);
        Assert.NotNull(enchanterDefinition?.Enchantment);
        var pvfRecipe = enchanterDefinition!.Enchantment!.CardRecipes[recipeId];
        Assert.Contains(new RecipeAmount(solventId, 5), pvfRecipe.Materials);
        Assert.Contains(new RecipeAmount(crystalId, 20), pvfRecipe.Materials);
        Assert.Contains(new RecipeAmount(soulEssenceId, 3), pvfRecipe.BeadMaterials);

        SeedEnchanter(fixture, recipeId);
        await fixture.SeedCore(cardSlot, StackableItemCore.Create(10, cardId, 5));
        await fixture.Seed(234, solventId, 20);
        await fixture.Seed(121, crystalId, 80);
        await fixture.Seed(235, soulEssenceId, 12);

        await Send(fixture, CraftBody(recipeId, 3, cardSlot));

        var ack = LastAcknowledgement(fixture)[15..];
        Assert.Equal(19, ack.Length);
        Assert.Equal(1, ack[0]);
        Assert.Equal(beadId, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(2)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(6)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(10)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(14)));
        Assert.Equal(2, fixture.Count(cardId));
        Assert.Equal(5, fixture.Count(solventId));
        Assert.Equal(20, fixture.Count(crystalId));
        Assert.Equal(3, fixture.Count(soulEssenceId));
        Assert.Equal(3, fixture.Count(beadId));
    }

    private static void SeedEnchanter(ShopFixture fixture, int recipeId) => fixture.Sql($"""
        INSERT INTO character_condition(character_id,pc_room_state) VALUES(1,0);
        INSERT INTO character_pvp_record(character_id) VALUES(1);
        INSERT INTO character_pvp_skill_state(character_id) VALUES(1);
        INSERT INTO character_settings(character_id) VALUES(1);
        INSERT INTO character_expert_job(character_id,expert_job_type,enchanter_endurance) VALUES(1,{(byte)ExpertJobType.Enchanter},300);
        INSERT INTO character_expert_job_recipes(character_id,recipe_id) VALUES(1,{recipeId});
        INSERT INTO character_skills(character_id,mode,page_index,slot,skill_id,level)
        VALUES(1,'pve',0,0,191,1);
        """);

    private static byte[] CraftBody(int recipeId, ushort attempts, short cardSlot)
    {
        var body = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(body, recipeId);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), attempts);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(6), cardSlot);
        return body;
    }

    private static ValueTask Send(ShopFixture fixture, byte[] body) =>
        EffectRequestTransport.SendRaw(fixture, new(1, Craft, 0, EffectRequestTransport.FreshSequence(fixture)), body);

    private static byte[] LastAcknowledgement(ShopFixture fixture) => fixture.Sender.Outbound.Frames.Last(frame =>
        frame[0] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) == Craft);

    private sealed class EnchanterBeadContent(int recipeId, int cardId, int beadId, IReadOnlyList<RecipeAmount> materials,
        IReadOnlyList<RecipeAmount> beadMaterials, int successPercent) : IExpertJobDefinitionSource
    {
        private readonly ExpertJobDefinition definition = new(
            ExpertJobType.Enchanter, [5, 20], [1000], new HashSet<int>(), new HashSet<int>(),
            new Dictionary<int, byte> { [191] = 1 }, 0, 300,
            new Dictionary<int, int> { [2] = NextRecipe }, new Dictionary<byte, int> { [0] = 1 })
        {
            Enchantment = new(
                new Dictionary<int, EnchanterCardRecipe>
                {
                    [recipeId] = new(0, 1, 191, materials, new Dictionary<int, int> { [cardId] = beadId })
                    {
                        BeadMaterials = beadMaterials,
                    },
                },
                new Dictionary<int, EnchanterCardRate> { [1] = new([successPercent], new(3, 3)) },
                1, 1, [new(1000, 300)]),
        };

        public ValueTask<ExpertJobDefinition?> FindAsync(ExpertJobType requested, CancellationToken ct) =>
            ValueTask.FromResult<ExpertJobDefinition?>(requested == ExpertJobType.Enchanter ? definition : null);
        public ValueTask<ExpertJobType?> FindDrawingJobAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult<ExpertJobType?>(itemId == recipeId ? ExpertJobType.Enchanter : null);
    }

    private sealed class BeadCompatibility(int cardId, int beadId, byte expectedUpgrade) : IEquipmentEnchantContentSource
    {
        public ValueTask<EquipmentEnchantDefinition?> ResolveAsync(int bead, int equipment, CancellationToken ct) =>
            ValueTask.FromResult<EquipmentEnchantDefinition?>(null);
        public ValueTask<bool> ValidateExpertCardAsync(int card, byte upgrade, int? equipment, CancellationToken ct) =>
            ValueTask.FromResult(card == cardId && upgrade == expectedUpgrade && equipment is null);
        public ValueTask<EquipmentEnchantDefinition?> ResolveExpertBeadAsync(int bead, byte upgrade, int? equipment, CancellationToken ct) =>
            ValueTask.FromResult<EquipmentEnchantDefinition?>(
                bead == beadId && upgrade == expectedUpgrade && equipment is null
                    ? new(beadId, cardId) : null);
    }

    private sealed class CraftContent(ExpertJobType type, int skill) : IExpertJobDefinitionSource
    {
        private readonly ExpertJobDefinition definition = new(type, [5, 20], [1000], new HashSet<int>(),
            new HashSet<int>(), new Dictionary<int, byte> { [skill] = 1 }, 0, 0,
            new Dictionary<int, int> { [2] = NextRecipe }, new Dictionary<byte, int>())
        {
            Production = new(
                new Dictionary<int, ExpertJobRecipeDefinition> { [Recipe] = new(1, skill, 1, [new(Material, 2)], new(Product, 3), 25, new(3, 3)) },
                [new(0, 100, new(3, 3))],
                new Dictionary<int, ExpertJobExtractorDefinition>(),
                new Dictionary<(int, int, int), ExpertJobExtractionRule>(),
                [], [], null),
        };
        public ValueTask<ExpertJobDefinition?> FindAsync(ExpertJobType requested, CancellationToken ct) =>
            ValueTask.FromResult<ExpertJobDefinition?>(requested == type ? definition : null);
        public ValueTask<ExpertJobType?> FindDrawingJobAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult<ExpertJobType?>(itemId == Recipe ? type : null);
    }
}
