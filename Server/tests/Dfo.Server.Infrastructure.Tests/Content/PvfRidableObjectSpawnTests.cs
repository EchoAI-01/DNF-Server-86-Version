using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Infrastructure.Content;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfRidableObjectSpawnTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Ridable_group_with_multiple_templates_emits_all_spawns_without_dungeon_whitelist()
    {
        var builder = BaseArchive();
        AddMonster(builder, 69000, "dornier1.mob", ridable: true);
        AddMonster(builder, 69001, "dornier2.mob", ridable: true);
        AddMonsterList(builder, (69000, "dornier1.mob"), (69001, "dornier2.mob"));

        var script = builder.AddScript("dungeon", "test.dgn");
        AddMazeHeader(script)
            .Tag("[randomized object creation]")
            .Tag("[select]").Int(2)
            .Tag("[regenerate]").Int(0)
            .Tag("[minimap icon]").Int(0)
            .Tag("[object]")
                .Tag("[map]").Int(2).Int(0)
                .Tag("[index]").Int(69000)
                .Tag("[team]").Tag("[neutral]")
                .Tag("[pos]").Int(1628).Int(199)
            .Tag("[/object]")
            .Tag("[object]")
                .Tag("[map]").Int(2).Int(0)
                .Tag("[index]").Int(69001)
                .Tag("[team]").Tag("[neutral]")
                .Tag("[pos]").Int(1765).Int(201)
            .Tag("[/object]")
            .Tag("[/randomized object creation]")
            .End();

        using var file = new BuiltArchive(builder);
        var logger = new RecordingLogger<PvfDungeonDefinitionSource>();
        var dungeon = await new PvfDungeonDefinitionSource(file.Provider, logger).GetAsync(164, default);

        Assert.NotNull(dungeon);
        var maze = Assert.Single(dungeon.Mazes);
        Assert.Null(maze.ConfigurationError);
        Assert.Equal<DungeonObjectSpawn>(
            [
                new DungeonObjectSpawn(new(2, 0), 1628, 199, 69000, 200, 0, false),
                new DungeonObjectSpawn(new(2, 0), 1765, 201, 69001, 200, 0, false),
            ],
            maze.InitialObjectSpawns);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Random_selection_ridable_group_is_skipped_with_warning()
    {
        var builder = BaseArchive();
        AddMonster(builder, 61235, "at_5t.mob", ridable: true);
        AddMonsterList(builder, (61235, "at_5t.mob"));

        var script = builder.AddScript("dungeon", "test.dgn");
        AddMazeHeader(script)
            .Tag("[randomized object creation]")
            .Tag("[select]").Int(1)
            .Tag("[regenerate]").Int(1)
            .Tag("[object]")
                .Tag("[map]").Int(0).Int(0)
                .Tag("[index]").Int(61235)
                .Tag("[team]").Tag("[neutral]")
                .Tag("[pos]").Int(206).Int(277)
            .Tag("[/object]")
            .Tag("[object]")
                .Tag("[map]").Int(2).Int(0)
                .Tag("[index]").Int(61235)
                .Tag("[team]").Tag("[neutral]")
                .Tag("[pos]").Int(222).Int(312)
            .Tag("[/object]")
            .Tag("[/randomized object creation]")
            .End();

        using var file = new BuiltArchive(builder);
        var logger = new RecordingLogger<PvfDungeonDefinitionSource>();
        var dungeon = await new PvfDungeonDefinitionSource(file.Provider, logger).GetAsync(164, default);

        Assert.NotNull(dungeon);
        var maze = Assert.Single(dungeon.Mazes);
        Assert.Empty(maze.InitialObjectSpawns);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("164", warning);
        Assert.Contains("[select]=1", warning);
        Assert.Contains("2", warning);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Non_ridable_hostile_and_passive_groups_are_ignored_without_warning()
    {
        var builder = BaseArchive();
        AddMonster(builder, 61235, "at_5t.mob", ridable: true);
        AddMonster(builder, 64024, "lion.mob", ridable: false);
        AddMonsterList(builder, (61235, "at_5t.mob"), (64024, "lion.mob"));

        var script = builder.AddScript("dungeon", "test.dgn");
        AddMazeHeader(script)
            .Tag("[randomized object creation]")
            .Tag("[select]").Int(1)
            .Tag("[object]")
                .Tag("[map]").Int(0).Int(0)
                .Tag("[index]").Int(64024)
                .Tag("[team]").Tag("[neutral]")
                .Tag("[pos]").Int(100).Int(200)
            .Tag("[/object]")
            .Tag("[/randomized object creation]")
            .Tag("[randomized object creation]")
            .Tag("[select]").Int(1)
            .Tag("[object]")
                .Tag("[map]").Int(0).Int(0)
                .Tag("[index]").Int(61235)
                .Tag("[team]").Tag("[monster]")
                .Tag("[pos]").Int(100).Int(200)
            .Tag("[/object]")
            .Tag("[/randomized object creation]")
            .Tag("[randomized object creation]")
            .Tag("[select]").Int(1)
            .Tag("[object]")
                .Tag("[object type]").Quoted("passive object")
                .Tag("[map]").Int(0).Int(0)
                .Tag("[index]").Int(61235)
                .Tag("[team]").Tag("[neutral]")
                .Tag("[pos]").Int(100).Int(200)
            .Tag("[/object]")
            .Tag("[/randomized object creation]")
            .End();

        using var file = new BuiltArchive(builder);
        var logger = new RecordingLogger<PvfDungeonDefinitionSource>();
        var dungeon = await new PvfDungeonDefinitionSource(file.Provider, logger).GetAsync(164, default);

        Assert.NotNull(dungeon);
        Assert.Empty(Assert.Single(dungeon.Mazes).InitialObjectSpawns);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Ridable_object_outside_occupied_cells_records_configuration_error()
    {
        var builder = BaseArchive();
        AddMonster(builder, 69000, "dornier1.mob", ridable: true);
        AddMonsterList(builder, (69000, "dornier1.mob"));

        var script = builder.AddScript("dungeon", "test.dgn");
        AddMazeHeader(script)
            .Tag("[randomized object creation]")
            .Tag("[select]").Int(1)
            .Tag("[object]")
                .Tag("[map]").Int(1).Int(0)
                .Tag("[index]").Int(69000)
                .Tag("[team]").Tag("[neutral]")
                .Tag("[pos]").Int(100).Int(200)
            .Tag("[/object]")
            .Tag("[/randomized object creation]")
            .End();

        using var file = new BuiltArchive(builder);
        var dungeon = await new PvfDungeonDefinitionSource(file.Provider, NullLogger<PvfDungeonDefinitionSource>.Instance)
            .GetAsync(164, default);

        Assert.NotNull(dungeon);
        var error = Assert.Single(dungeon.Mazes).ConfigurationError;
        Assert.NotNull(error);
        Assert.Contains("ridable object 69000", error);
        Assert.Contains("(1,0)", error);
    }

    [SkippableFact]
    public async Task Breeding_ground_emits_four_dornier_vehicles_in_all_declared_mazes()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var logger = new RecordingLogger<PvfDungeonDefinitionSource>();
        var dungeon = await new PvfDungeonDefinitionSource(provider, logger).GetAsync(164, default);

        Assert.NotNull(dungeon);
        Assert.Empty(logger.Warnings);

        var quest1973 = dungeon.Mazes[9];
        Assert.Equal(1973, quest1973.QuestConnection?.QuestId);
        Assert.Null(quest1973.ConfigurationError);
        Assert.Equal<DungeonObjectSpawn>(
            [
                new DungeonObjectSpawn(new(2, 0), 1628, 199, 69000, 200, 0, false),
                new DungeonObjectSpawn(new(2, 0), 1765, 201, 69001, 200, 0, false),
                new DungeonObjectSpawn(new(2, 0), 1629, 259, 69002, 200, 0, false),
                new DungeonObjectSpawn(new(2, 0), 1762, 265, 69003, 200, 0, false),
            ],
            quest1973.InitialObjectSpawns);

        foreach (var (mazeIndex, cell) in new (int, MazeCell)[]
        {
            (0, new(2, 1)),
            (4, new(1, 0)),
            (13, new(1, 0)),
            (18, new(2, 0)),
        })
        {
            var maze = dungeon.Mazes[mazeIndex];
            Assert.Null(maze.ConfigurationError);
            Assert.Equal([69000, 69001, 69002, 69003], maze.InitialObjectSpawns.Select(s => s.ObjectId));
            Assert.All(maze.InitialObjectSpawns, spawn =>
            {
                Assert.Equal(cell, spawn.Cell);
                Assert.Equal(200, spawn.Team);
                Assert.Equal(0, spawn.SpawnMode);
                Assert.False(spawn.Regenerate);
            });
        }
    }

    [SkippableTheory]
    [InlineData(3032)]
    [InlineData(3033)]
    public async Task Blue_marble_random_at5t_groups_are_skipped_with_warning(int dungeonId)
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var logger = new RecordingLogger<PvfDungeonDefinitionSource>();
        var dungeon = await new PvfDungeonDefinitionSource(provider, logger).GetAsync(dungeonId, default);

        Assert.NotNull(dungeon);
        Assert.All(dungeon.Mazes, maze => Assert.Empty(maze.InitialObjectSpawns));
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains(dungeonId.ToString(), warning);
        Assert.Contains("[select]=1", warning);
    }

    [SkippableFact]
    public async Task Blue_marble_3080_parses_four_dornier_templates()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var logger = new RecordingLogger<PvfDungeonDefinitionSource>();
        var dungeon = await new PvfDungeonDefinitionSource(provider, logger).GetAsync(3080, default);

        Assert.NotNull(dungeon);
        Assert.Empty(logger.Warnings);
        var maze = Assert.Single(dungeon.Mazes);
        Assert.Equal([69000, 69001, 69002, 69003], maze.InitialObjectSpawns.Select(s => s.ObjectId));
        Assert.All(maze.InitialObjectSpawns, spawn => Assert.Equal(new MazeCell(2, 1), spawn.Cell));
    }

    [SkippableTheory]
    [InlineData(200)]
    [InlineData(218)]
    [InlineData(3103)]
    [InlineData(5008)]
    public async Task Non_ridable_and_passive_object_dungeons_remain_empty_without_warning(int dungeonId)
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var logger = new RecordingLogger<PvfDungeonDefinitionSource>();
        var dungeon = await new PvfDungeonDefinitionSource(provider, logger).GetAsync(dungeonId, default);

        Assert.NotNull(dungeon);
        Assert.All(dungeon.Mazes, maze => Assert.Empty(maze.InitialObjectSpawns));
        Assert.Empty(logger.Warnings);
    }

    [SkippableFact]
    public async Task North_gate_and_battleship_deck_preserve_existing_walker_spawns()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var logger = new RecordingLogger<PvfDungeonDefinitionSource>();
        var source = new PvfDungeonDefinitionSource(provider, logger);

        var northGate = await source.GetAsync(88, default);
        Assert.NotNull(northGate);
        Assert.Equal(
            new DungeonObjectSpawn(new(3, 1), 216, 240, 61235, 200, 0, false),
            Assert.Single(northGate.Mazes[0].InitialObjectSpawns));

        var deck = await source.GetAsync(4109, default);
        Assert.NotNull(deck);
        var deckSpawns = Assert.Single(deck.Mazes).InitialObjectSpawns;
        Assert.Equal(4, deckSpawns.Length);
        Assert.All(deckSpawns, spawn =>
        {
            Assert.Equal(new MazeCell(3, 0), spawn.Cell);
            Assert.Equal(110021, spawn.ObjectId);
            Assert.Equal(200, spawn.Team);
            Assert.Equal(0, spawn.SpawnMode);
            Assert.False(spawn.Regenerate);
        });
        Assert.Empty(logger.Warnings);
    }

    private static PvfArchiveBuilder BaseArchive()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("dungeon", "dungeon.lst").Int(164).Quoted("test.dgn").End();
        return builder;
    }

    private static void AddMonsterList(PvfArchiveBuilder builder, params (int Id, string Path)[] entries)
    {
        var list = builder.AddScript("monster", "monster.lst");
        foreach (var (id, path) in entries)
            list.Int(id).Quoted(path);
        list.End();
    }

    private static void AddMonster(PvfArchiveBuilder builder, int id, string fileName, bool ridable)
    {
        var mob = builder.AddScript("monster", fileName).Tag("[name]").Quoted($"mob-{id}");
        if (ridable)
            mob.Tag("[monster object type]").Quoted("[ridable object]");
        mob.End();
    }

    private static PvfArchiveBuilder.ScriptWriter AddMazeHeader(PvfArchiveBuilder.ScriptWriter script) =>
        script.Tag("[maze info]")
            .Tag("[size]").Int(3).Int(1)
            .Tag("[greed]").Quoted("BBAABB")
            .Tag("[map specification]").Quoted("map").Int(0).Int(0).Int(10).Quoted("boss").Int(2).Int(0).Int(11)
            .Tag("[start map]").Int(0).Int(0)
            .Tag("[boss map]").Int(2).Int(0);

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }

    private sealed class BuiltArchive : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"pvf-ridable-{Guid.NewGuid():N}.pvf");
        internal PvfArchiveProvider Provider { get; }

        internal BuiltArchive(PvfArchiveBuilder builder)
        {
            File.WriteAllBytes(path, builder.Build());
            Provider = new(new PvfContentOptions { ArchivePath = path });
        }

        public void Dispose()
        {
            Provider.Dispose();
            File.Delete(path);
        }
    }
}
