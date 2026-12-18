using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.DungeonEntry;
using Dfo.Server.Testing;

namespace Dfo.Server.Protocol.Tests.Game.DungeonEntry;

public sealed class NorthGateStartMapTests
{
    [PvfTheory]
    [InlineData(0, 3, 1, 22435, "0101D8000000F000000033EF0000C800000000000000FF")]
    [InlineData(0, 0, 1, 22428, "00FF")]
    [InlineData(2159, 0, 1, 57350, "0101AF0200004401000033EF0000C800000000000000FF")]
    [InlineData(2161, 0, 1, 57364, "00FF")]
    public async Task Start_map_projects_only_the_vehicle_declared_for_the_selected_maze(
        int questId, byte x, byte y, int mapId, string expectedTail)
    {
        using var provider = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new DungeonStructureRuleService(new PvfDungeonDefinitionSource(provider, Microsoft.Extensions.Logging.Abstractions.NullLogger<PvfDungeonDefinitionSource>.Instance),
            new PvfDungeonMapDefinitionSource(provider), TestRequired.NoQuests);
        var facts = questId == 0 ? DungeonEntryFacts.None
            : new DungeonEntryFacts(0, [questId], [], DungeonEntryIntent.Directed(88));
        var layout = await rules.ResolveAsync(88, facts, 123, default);
        Assert.NotNull(layout);

        var cell = new MazeCell(x, y);
        Assert.Contains(mapId, layout.Cells[cell].MapCandidates);
        var run = new DungeonRunState(layout, cell, mapId, new HashSet<MazeCell> { cell },
            DateTimeOffset.UnixEpoch, CurrentCellState: DungeonCellSeed.CompleteEmpty(cell, mapId).Snapshot());
        var expected = Convert.FromHexString(expectedTail);

        var first = DungeonEntryPayloadCodec.EncodeStartMap(run, true, [], 1, []);
        Assert.Equal(expected, first[^expected.Length..]);
        var revisit = DungeonEntryPayloadCodec.EncodeStartMap(run, false, [], 1, []);
        Assert.Equal(23, revisit.Length);
        Assert.Equal(new byte[] { 0, 0xFF }, revisit[^2..]);
    }

    [PvfFact]
    public async Task Breeding_quest_1973_start_map_emits_four_dornier_vehicles_on_first_entry_to_58280_only()
    {
        using var provider = new PvfArchiveProvider(new PvfContentOptions());
        var rules = new DungeonStructureRuleService(
            new PvfDungeonDefinitionSource(provider, Microsoft.Extensions.Logging.Abstractions.NullLogger<PvfDungeonDefinitionSource>.Instance),
            new PvfDungeonMapDefinitionSource(provider),
            TestRequired.NoQuests);
        var facts = new DungeonEntryFacts(0, [1973], [], DungeonEntryIntent.Directed(164));
        var layout = await rules.ResolveAsync(164, facts, 123, default);
        Assert.NotNull(layout);
        Assert.Equal(9, layout.MazeIndex);

        var vehicleCell = new MazeCell(2, 0);
        Assert.Contains(58280, layout.Cells[vehicleCell].MapCandidates);
        var vehicleRun = new DungeonRunState(layout, vehicleCell, 58280, new HashSet<MazeCell> { vehicleCell },
            DateTimeOffset.UnixEpoch, CurrentCellState: DungeonCellSeed.CompleteEmpty(vehicleCell, 58280).Snapshot());

        var first = DungeonEntryPayloadCodec.EncodeStartMap(vehicleRun, true, [], 1, []);
        const int vehicleCount = 4;
        const int recordBytes = 5 * sizeof(int);
        var tailOffset = first.Length - (3 + vehicleCount * recordBytes);
        using var reader = new BinaryReader(new MemoryStream(first, tailOffset, 3 + vehicleCount * recordBytes));
        Assert.Equal((byte)1, reader.ReadByte());
        Assert.Equal((byte)vehicleCount, reader.ReadByte());
        var expected = new (int X, int Y, int ObjectId)[]
        {
            (1628, 199, 69000),
            (1765, 201, 69001),
            (1629, 259, 69002),
            (1762, 265, 69003),
        };
        foreach (var (x, y, objectId) in expected)
        {
            Assert.Equal(x, reader.ReadInt32());
            Assert.Equal(y, reader.ReadInt32());
            Assert.Equal(objectId, reader.ReadInt32());
            Assert.Equal(200, reader.ReadInt32());
            Assert.Equal(0, reader.ReadInt32());
        }
        Assert.Equal((byte)0xFF, reader.ReadByte());

        var revisit = DungeonEntryPayloadCodec.EncodeStartMap(vehicleRun, false, [], 1, []);
        Assert.Equal(23, revisit.Length);
        Assert.Equal(new byte[] { 0, 0xFF }, revisit[^2..]);

        var startCell = new MazeCell(0, 2);
        Assert.Contains(58277, layout.Cells[startCell].MapCandidates);
        var startRun = new DungeonRunState(layout, startCell, 58277, new HashSet<MazeCell> { startCell },
            DateTimeOffset.UnixEpoch, CurrentCellState: DungeonCellSeed.CompleteEmpty(startCell, 58277).Snapshot());
        var startFrame = DungeonEntryPayloadCodec.EncodeStartMap(startRun, true, [], 1, []);
        Assert.Equal(new byte[] { 0, 0xFF }, startFrame[^2..]);
    }
}
