using Dfo.Server.Testing;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;

namespace Dfo.Server.Application.Tests.World;

public sealed class DungeonStructureSelectionTests
{
    private static readonly MazeCell Left = new(0, 0);
    private static readonly MazeCell Right = new(1, 0);
    private static readonly DungeonPathDirection Horizontal = DungeonPathDirection.Left | DungeonPathDirection.Right;

    [Fact]
    public async Task Implicit_maps_use_owner_kind_pattern_and_entrance_not_filename_coordinates()
    {
        var layout = Layout(new(Horizontal, [], []));
        var source = new Maps([
            Map(10, Horizontal, DungeonPathDirection.Right), // wrong entrance
            Map(11, DungeonPathDirection.All, DungeonPathDirection.Left), // wrong pattern
            Map(12, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss),
            Map(13, Horizontal, DungeonPathDirection.Left),
            Map(14, Horizontal, DungeonPathDirection.Left, dungeonId: 2),
        ]);
        var selected = await Rules(source).SelectMapAsync(layout, Left, Right, default);
        Assert.Equal(13, selected.MapId);
        Assert.Null(selected.Failure);
    }

    [Fact]
    public async Task Explicit_candidates_are_filtered_by_entrance_and_all_valid_candidates_are_reachable()
    {
        var layout = Layout(new(Horizontal, [10, 11, 12], []));
        var rules = Rules(new Maps([
            Map(10, Horizontal, DungeonPathDirection.Left),
            Map(11, Horizontal, DungeonPathDirection.Left),
            Map(12, Horizontal, DungeonPathDirection.Right),
        ]));
        var selected = new HashSet<int>();
        for (var seed = 0; seed < 100; seed++)
            selected.Add((await rules.SelectMapAsync(layout with { Seed = seed }, Left, Right, default)).MapId!.Value);
        Assert.Equal(new HashSet<int> { 10, 11 }, selected);
        Assert.Equal(await rules.SelectMapAsync(layout, Left, Right, default),
            await rules.SelectMapAsync(layout, Left, Right, default));
    }

    [Fact]
    public async Task Explicit_candidates_use_entrances_without_requiring_the_random_pool_pattern()
    {
        var layout = Layout(new(Horizontal, [10, 11, 12], []));
        var wrongPattern = Map(10, DungeonPathDirection.All, DungeonPathDirection.Left);
        var differentPairs = Map(11, Horizontal, DungeonPathDirection.Right) with
        {
            Connections = [new(Horizontal, DungeonPathDirection.Right),
                new(DungeonPathDirection.All, DungeonPathDirection.Left)],
        };
        var rules = Rules(new Maps([wrongPattern, differentPairs, Map(12, Horizontal, DungeonPathDirection.Left)]));
        var selected = new HashSet<int>();
        for (var seed = 0; seed < 100; seed++)
            selected.Add((await rules.SelectMapAsync(layout with { Seed = seed }, Left, Right, default)).MapId!.Value);
        Assert.Equal(new HashSet<int> { 10, 11, 12 }, selected);
    }

    [Fact]
    public async Task Implicit_candidates_still_require_pattern_and_entrance_in_the_same_pair()
    {
        var layout = Layout(new(Horizontal, [], []));
        var differentPairs = Map(10, Horizontal, DungeonPathDirection.Right) with
        {
            Connections = [new(Horizontal, DungeonPathDirection.Right),
                new(DungeonPathDirection.All, DungeonPathDirection.Left)],
        };
        var rules = Rules(new Maps([differentPairs, Map(11, Horizontal, DungeonPathDirection.Left)]));
        Assert.Equal(11, (await rules.SelectMapAsync(layout, Left, Right, default)).MapId);
    }

    [Fact]
    public async Task Explicit_start_uses_declared_resources_without_random_pool_pattern_or_entrance_filters()
    {
        var layout = Layout(new(Horizontal, [10, 11], [])) with { StartCell = Right };
        var rules = Rules(new Maps([Map(10, DungeonPathDirection.All, DungeonPathDirection.All),
            Map(11, Horizontal, DungeonPathDirection.None)]));
        var selected = new HashSet<int>();
        for (var seed = 0; seed < 100; seed++)
            selected.Add((await rules.SelectMapAsync(layout with { Seed = seed }, null, Right, default)).MapId!.Value);
        Assert.Equal(new HashSet<int> { 10, 11 }, selected);
    }

    [Fact]
    public async Task Missing_declared_pattern_does_not_invent_a_four_door_requirement()
    {
        var layout = Layout(DungeonCellDefinition.Fixed(10));
        var rules = Rules(new Maps([Map(10, DungeonPathDirection.Left, DungeonPathDirection.Left)]));
        Assert.Equal(10, (await rules.SelectMapAsync(layout, Left, Right, default)).MapId);
    }

    [Fact]
    public async Task Incompatible_explicit_candidates_do_not_fall_back_to_the_implicit_pool()
    {
        var layout = Layout(new(Horizontal, [10], []));
        var rules = Rules(new Maps([Map(10, Horizontal, DungeonPathDirection.Right), Map(11, Horizontal, DungeonPathDirection.Left)]));
        var result = await rules.SelectMapAsync(layout, Left, Right, default);
        Assert.Null(result.MapId);
        Assert.Equal(DungeonMapSelectionFailure.NoCompatibleMap, result.Failure);
    }

    [Fact]
    public async Task Only_the_selected_boss_cell_uses_the_boss_candidate_list()
    {
        var layout = Layout(new(Horizontal, [10], [11]));
        var rules = Rules(new Maps([Map(10, Horizontal, DungeonPathDirection.Left),
            Map(11, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss)]));
        Assert.Equal(10, (await rules.SelectMapAsync(layout, Left, Right, default)).MapId);
        Assert.Equal(11, (await rules.SelectMapAsync(layout with { BossCell = Right }, Left, Right, default)).MapId);
    }

    [Fact]
    public async Task Implicit_start_uses_start_area_pool_instead_of_the_ordinary_room_pool()
    {
        var layout = Layout(new(Horizontal, [], [])) with { StartCell = Right };
        var rules = Rules(new Maps([Map(10, Horizontal, Horizontal),
            Map(11, Horizontal, Horizontal) with { HasStartArea = true }]));
        Assert.Equal(11, (await rules.SelectMapAsync(layout, null, Right, default)).MapId);
    }

    [Fact]
    public async Task Boss_without_explicit_boss_candidates_uses_the_boss_pool_not_the_ordinary_binding()
    {
        var layout = Layout(new(Horizontal, [10], [])) with { BossCell = Right };
        var rules = Rules(new Maps([Map(10, Horizontal, DungeonPathDirection.Left),
            Map(11, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss)]));
        Assert.Equal(11, (await rules.SelectMapAsync(layout, Left, Right, default)).MapId);
    }

    [Fact]
    public async Task An_unselected_boss_declaration_does_not_replace_the_ordinary_pool_with_dummy_maps()
    {
        var layout = Layout(new(Horizontal, [], [12]));
        var rules = Rules(new Maps([Map(10, Horizontal, DungeonPathDirection.Left),
            Map(11, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Dummy),
            Map(12, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss)]));
        Assert.Equal(10, (await rules.SelectMapAsync(layout, Left, Right, default)).MapId);
    }

    [Fact]
    public async Task Adjacent_cells_without_matching_doors_are_refused()
    {
        var layout = Layout(new(DungeonPathDirection.Right, [10], []));
        var result = await Rules(new Maps([Map(10, Horizontal, Horizontal)]))
            .SelectMapAsync(layout, Left, Right, default);
        Assert.Equal(DungeonMapSelectionFailure.Disconnected, result.Failure);
        Assert.False(layout.CanTraverse(Left, Right));
    }

    [Theory]
    [InlineData(1, 0, DungeonPathDirection.Left)]
    [InlineData(-1, 0, DungeonPathDirection.Right)]
    [InlineData(0, 1, DungeonPathDirection.Up)]
    [InlineData(0, -1, DungeonPathDirection.Down)]
    public void Entrance_is_the_side_of_the_destination_cell(int dx, int dy, DungeonPathDirection entrance) =>
        Assert.Equal(entrance, DungeonLayout.EntranceFrom(new(1, 1), new((byte)(1 + dx), (byte)(1 + dy))));

    [Fact, Trait("Category", "Unit")]
    public async Task Explicit_weighted_boss_candidates_draw_all_maps_according_to_declared_weights()
    {
        int[] weighted = [17145, 17148, 17145, 17148, 17139, 17144, 17145, 17148];
        var layout = Layout(new(Horizontal, [], weighted)) with { BossCell = Right };
        var rules = Rules(new Maps([
            Map(17145, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss),
            Map(17148, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss),
            Map(17139, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss),
            Map(17144, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss),
        ]));

        var counts = new Dictionary<int, int>();
        const int samples = 8000;
        for (var seed = 0; seed < samples; seed++)
        {
            var picked = (await rules.SelectMapAsync(layout with { Seed = seed }, Left, Right, default)).MapId!.Value;
            counts[picked] = counts.GetValueOrDefault(picked) + 1;
        }

        Assert.Equal(new HashSet<int> { 17145, 17148, 17139, 17144 }, counts.Keys.ToHashSet());
        Assert.InRange(counts[17145] / (double)samples, 0.34, 0.41);
        Assert.InRange(counts[17148] / (double)samples, 0.34, 0.41);
        Assert.InRange(counts[17139] / (double)samples, 0.09, 0.16);
        Assert.InRange(counts[17144] / (double)samples, 0.09, 0.16);
        Assert.Equal(
            await rules.SelectMapAsync(layout with { Seed = 12345 }, Left, Right, default),
            await rules.SelectMapAsync(layout with { Seed = 12345 }, Left, Right, default));
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Choose_linked_next_respects_weights_no_selection_and_unconditional_filter()
    {
        var sloteStage1 = new LinkedDungeonDefinition([new(2016, 100, -1)], 0, [], null);
        for (var seed = 0; seed < 32; seed++)
            Assert.Equal(2016, DungeonStructureRuleService.ChooseLinkedNext(sloteStage1, seed));

        var circus = new LinkedDungeonDefinition([new(4114, 50, -1)], 50, [], null);
        var selectedCount = 0;
        const int samples = 2000;
        for (var seed = 0; seed < samples; seed++)
        {
            var next = DungeonStructureRuleService.ChooseLinkedNext(circus, seed);
            Assert.True(next is null or 4114);
            if (next == 4114) selectedCount++;
        }
        Assert.InRange(selectedCount / (double)samples, 0.44, 0.56);
        Assert.Equal(
            DungeonStructureRuleService.ChooseLinkedNext(circus, 777),
            DungeonStructureRuleService.ChooseLinkedNext(circus, 777));

        var conditionedOnly = new LinkedDungeonDefinition([new(301, 100, 42)], 0, [], null);
        Assert.Null(DungeonStructureRuleService.ChooseLinkedNext(conditionedOnly, 0));

        var ordinaryMaze = new MazeDefinition(0, 2, 1,
            new Dictionary<MazeCell, DungeonCellDefinition>
            {
                [Left] = new(Horizontal, [10], []),
                [Right] = new(Horizontal, [], [11]),
            },
            [Left], [Right]);
        var questMaze = new MazeDefinition(1, 2, 1,
            new Dictionary<MazeCell, DungeonCellDefinition>
            {
                [Left] = new(Horizontal, [10], []),
                [Right] = new(Horizontal, [], [11]),
            },
            [Left], [Right],
            QuestConnection: new(DungeonQuestConnectionState.Active, 9001, -1));
        var definition = new DungeonDefinition(2016, "dungeon/slote2.dgn", 0, true, [ordinaryMaze, questMaze])
        {
            LinkedDungeon = new([new(2008, 100, -1)], 0, [2014], null),
        };
        var rules = new DungeonStructureRuleService(new SingleDefinition(definition),
            new Maps([
                Map(10, Horizontal, DungeonPathDirection.All, dungeonId: 2016),
                Map(11, Horizontal, DungeonPathDirection.Left, DungeonMapKind.Boss, dungeonId: 2016),
            ]),
            TestRequired.NoQuests);

        var continued = await rules.ResolveAsync(2016,
            new(Dfo.Server.Data.World.DungeonDifficulty.Adventure, [9001], [],
                DungeonEntryIntent.LinkedContinuation(2016, 2014, Dfo.Server.Data.World.DungeonDifficulty.Adventure)),
            7, default);
        Assert.NotNull(continued);
        Assert.Equal(0, continued.MazeIndex);
        Assert.Equal(DungeonRunPurpose.Ordinary, continued.Purpose);
        Assert.Equal(2008, continued.LinkedNextDungeonId);

        var storyRun = await rules.ResolveAsync(2016,
            new(Dfo.Server.Data.World.DungeonDifficulty.Adventure, [9001], [],
                DungeonEntryIntent.Directed(2016)),
            7, default);
        Assert.NotNull(storyRun);
        Assert.Equal(1, storyRun.MazeIndex);
        Assert.Null(storyRun.LinkedNextDungeonId);
    }

    private sealed class SingleDefinition(DungeonDefinition definition) : IDungeonDefinitionSource
    {
        public ValueTask<DungeonDefinition?> GetAsync(int dungeonId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<DungeonDefinition?>(dungeonId == definition.DungeonId ? definition : null);
    }

    private static DungeonLayout Layout(DungeonCellDefinition right) => new(1, 0, 2, 1, Left,
        new(9, 9), 1, 42, new Dictionary<MazeCell, DungeonCellDefinition>
        { [Left] = new(Horizontal, [1], []), [Right] = right });

    private static DungeonMapDefinition Map(int id, DungeonPathDirection pattern, DungeonPathDirection entrance,
        DungeonMapKind kind = DungeonMapKind.Normal, int dungeonId = 1) => new(id, [dungeonId], kind, [new(pattern, entrance)], false);

    private static DungeonStructureRuleService Rules(Maps maps) => new(new Definitions(), maps, TestRequired.NoQuests);
    private sealed class Definitions : IDungeonDefinitionSource
    {
        public ValueTask<DungeonDefinition?> GetAsync(int dungeonId, CancellationToken cancellationToken) => ValueTask.FromResult<DungeonDefinition?>(null);
    }
    private sealed class Maps(IReadOnlyList<DungeonMapDefinition> values) : IDungeonMapDefinitionSource
    {
        public ValueTask<DungeonMapDefinition?> GetAsync(int mapId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(values.SingleOrDefault(value => value.MapId == mapId));
        public ValueTask<IReadOnlyList<DungeonMapDefinition>> ListForDungeonAsync(int dungeonId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DungeonMapDefinition>>(values.Where(value => value.DungeonIds.Contains(dungeonId)).ToArray());
    }
}
