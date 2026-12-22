using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.World;

[Trait("Category", "Unit")]
public sealed class MoroLaboratoryRuleTests
{
    [Fact]
    public async Task Layout_uses_the_supplied_seed_and_refuses_wrong_defense_maps_or_rewards()
    {
        const int defenseMap = 25643;
        var facts = DungeonEntryFacts.None;
        MoroLaboratoryRuleService Rules(int bossMap, string category)
        {
            var layouts = TestRequired.Absent<IDungeonStructureRuleService>((method, args) =>
            {
                Assert.Equal(nameof(IDungeonStructureRuleService.ResolveAsync), method.Name);
                Assert.Equal(MoroLaboratory.DungeonId, (int)args![0]!);
                Assert.Equal(facts, (DungeonEntryFacts)args[1]!);
                var seed = (int)args[2]!;
                var map = 25000 + new Random(seed).Next(100);
                var cell = new MazeCell(0, 0);
                var cells = new Dictionary<MazeCell, DungeonCellDefinition>
                {
                    [cell] = DungeonCellDefinition.Fixed(map) with { BossMapCandidates = [bossMap] },
                };
                return ValueTask.FromResult<DungeonLayout?>(new(MoroLaboratory.DungeonId, 0, 1, 1,
                    cell, cell, map, seed, cells));
            });
            var items = TestRequired.Absent<IItemCatalogSource>((method, args) =>
                method.Name == nameof(IItemCatalogSource.FindAsync)
                    ? ValueTask.FromResult<ItemCatalogEntry?>(new((int)args![0]!, "fragment", category, null, null, null))
                    : null);
            return new(TestRequired.Absent<ITownDefinitionSource>(), layouts, items, new(30, 2),
                TestRequired.Absent<IDailyResetRuleService>());
        }

        const int seed = 47;
        var layout = Assert.IsType<DungeonLayout>(await Rules(defenseMap, "material").PrepareAsync(facts, 85, seed, default));
        var replay = Assert.IsType<DungeonLayout>(await Rules(defenseMap, "material").PrepareAsync(facts, 85, seed, default));
        Assert.Equal(seed, layout.Seed);
        Assert.Equal(25000 + new Random(seed).Next(100), layout.StartRoomMapId);
        Assert.Equal(layout.StartRoomMapId, replay.StartRoomMapId);
        Assert.Equal(layout.Mode, replay.Mode);
        Assert.False(layout.ConsumesFatigue);
        Assert.Equal((byte?)85, layout.FixedMonsterLevel);
        Assert.Null(await Rules(defenseMap + 1, "material").PrepareAsync(facts, 85, seed, default));
        Assert.Null(await Rules(defenseMap, "consumable").PrepareAsync(facts, 85, seed, default));
    }
}
