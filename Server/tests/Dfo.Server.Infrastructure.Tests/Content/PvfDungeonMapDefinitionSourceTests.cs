using Dfo.Server.Abstractions.Content;
using Dfo.Server.Infrastructure.Content;
using Dfo.Pvf.Tests.Support;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfDungeonMapDefinitionSourceTests
{
    [SkippableTheory]
    [InlineData(4602, 17, DungeonPathDirection.Up | DungeonPathDirection.Down, DungeonPathDirection.Down)]
    [InlineData(3408, 23, DungeonPathDirection.Right | DungeonPathDirection.Down, DungeonPathDirection.Right)]
    public async Task Map_connections_after_tile_and_actor_blocks_are_read(
        int mapId, int owner, DungeonPathDirection pattern, DungeonPathDirection entrance)
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var map = await new PvfDungeonMapDefinitionSource(provider).GetAsync(mapId, default);
        Assert.NotNull(map);
        Assert.Contains(owner, map.DungeonIds);
        Assert.Equal(new DungeonMapConnection(pattern, entrance), Assert.Single(map.Connections));
    }

    [Fact]
    public async Task Root_metadata_after_content_blocks_is_read_without_leaking_nested_metadata()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("map", "map.lst").Int(1).Quoted("test.map").End();
        builder.AddScript("map", "test.map")
            .Tag("[tile]").Quoted("tile.til").Tag("[/tile]")
            .Tag("[monster]").Tag("[dungeon]").Int(999).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[boss]").Tag("[greed]").Quoted("PP PP")
            .Tag("[dungeon start area]").Int(1).Int(2).Int(3).Int(4).Tag("[/monster]")
            .Tag("[dungeon]").Int(23).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[normal]").Tag("[greed]").Quoted("JJ BB").End();
        var path = Path.Combine(Path.GetTempPath(), $"pvf-map-metadata-{Guid.NewGuid():N}.pvf");
        try
        {
            File.WriteAllBytes(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            var source = new PvfDungeonMapDefinitionSource(provider);
            var map = await source.GetAsync(1, default);
            Assert.NotNull(map);
            Assert.Equal([23], map.DungeonIds);
            Assert.Equal(DungeonMapKind.Normal, map.Kind);
            Assert.False(map.HasStartArea);
            Assert.Equal(new DungeonMapConnection(DungeonPathDirection.Right | DungeonPathDirection.Down,
                DungeonPathDirection.Right), Assert.Single(map.Connections));
            Assert.Empty(await source.ListForDungeonAsync(999, default));
            Assert.Single(await source.ListForDungeonAsync(23, default));
        }
        finally { File.Delete(path); }
    }

    [SkippableFact]
    public async Task Historical_spider_start_map_uses_dungeon_start_area_marker()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfDungeonMapDefinitionSource(provider);
        var map = await source.GetAsync(4401, default);
        Assert.NotNull(map);
        Assert.True(map.HasStartArea);
        Assert.Contains(32, map.DungeonIds);
        Assert.Equal(DungeonPathDirection.Right, Assert.Single(map.Connections).Pattern);
    }

    [SkippableFact]
    public async Task Real_map_metadata_separates_pattern_and_entrance_and_indexes_ownership()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfDungeonMapDefinitionSource(provider);
        var map = await source.GetAsync(15305, default);
        Assert.NotNull(map);
        Assert.Contains(77, map.DungeonIds);
        Assert.Equal(DungeonMapKind.Normal, map.Kind);
        Assert.Equal(new DungeonMapConnection(DungeonPathDirection.Right | DungeonPathDirection.Left,
            DungeonPathDirection.Right | DungeonPathDirection.Left), Assert.Single(map.Connections));
        var pool = await source.ListForDungeonAsync(77, default);
        Assert.Contains(pool, value => value.MapId == 15305);
        Assert.Contains(pool, value => value.MapId == 15310);
        Assert.Contains(pool, value => value.MapId == 15269 && value.Kind == DungeonMapKind.Boss);
        Assert.All(pool, value => Assert.Contains(77, value.DungeonIds));
    }

    [Fact]
    public async Task Map_giveup_penalty_exemption_reads_root_flag_allows_duplicates_and_ignores_nested_tags()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("map", "map.lst")
            .Int(1).Quoted("exempt.map")
            .Int(2).Quoted("duplicate.map")
            .Int(3).Quoted("zero.map")
            .Int(4).Quoted("nested.map")
            .Int(5).Quoted("invalid.map")
            .Int(6).Quoted("last_wins_zero.map")
            .Int(7).Quoted("invalid_earlier.map")
            .End();
        builder.AddScript("map", "exempt.map")
            .Tag("[Use GiveUpPenalty]").Int(1)
            .Tag("[dungeon]").Int(5000).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[normal]")
            .Tag("[greed]").Quoted("BB BB").End();
        builder.AddScript("map", "duplicate.map")
            .Tag("[Use GiveUpPenalty]").Int(0)
            .Tag("[Use GiveUpPenalty]").Int(1)
            .Tag("[dungeon]").Int(3524).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[normal]")
            .Tag("[greed]").Quoted("BB BB").End();
        builder.AddScript("map", "zero.map")
            .Tag("[Use GiveUpPenalty]").Int(0)
            .Tag("[dungeon]").Int(1).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[normal]")
            .Tag("[greed]").Quoted("BB BB").End();
        builder.AddScript("map", "nested.map")
            .Tag("[monster]").Tag("[Use GiveUpPenalty]").Int(1).Tag("[/monster]")
            .Tag("[dungeon]").Int(1).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[normal]")
            .Tag("[greed]").Quoted("BB BB").End();
        builder.AddScript("map", "invalid.map")
            .Tag("[Use GiveUpPenalty]").Int(2)
            .Tag("[dungeon]").Int(1).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[normal]")
            .Tag("[greed]").Quoted("BB BB").End();
        builder.AddScript("map", "last_wins_zero.map")
            .Tag("[Use GiveUpPenalty]").Int(1)
            .Tag("[Use GiveUpPenalty]").Int(0)
            .Tag("[dungeon]").Int(1).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[normal]")
            .Tag("[greed]").Quoted("BB BB").End();
        builder.AddScript("map", "invalid_earlier.map")
            .Tag("[Use GiveUpPenalty]").Int(2)
            .Tag("[Use GiveUpPenalty]").Int(1)
            .Tag("[dungeon]").Int(1).Tag("[/dungeon]")
            .Tag("[type]").Quoted("[normal]")
            .Tag("[greed]").Quoted("BB BB").End();
        var path = Path.Combine(Path.GetTempPath(), $"pvf-map-giveup-{Guid.NewGuid():N}.pvf");
        try
        {
            File.WriteAllBytes(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            var source = new PvfDungeonMapDefinitionSource(provider);
            Assert.True((await source.GetAsync(1, default))!.NoGiveupPenalty);
            Assert.True((await source.GetAsync(2, default))!.NoGiveupPenalty);
            Assert.False((await source.GetAsync(3, default))!.NoGiveupPenalty);
            Assert.False((await source.GetAsync(4, default))!.NoGiveupPenalty);
            await Assert.ThrowsAsync<InvalidDataException>(async () => await source.GetAsync(5, default));
            Assert.False((await source.GetAsync(6, default))!.NoGiveupPenalty);
            await Assert.ThrowsAsync<InvalidDataException>(async () => await source.GetAsync(7, default));
        }
        finally { File.Delete(path); }
    }

    [SkippableFact]
    public async Task Real_training_room_and_exempt_maps_declare_no_giveup_penalty_while_ordinary_maps_do_not()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfDungeonMapDefinitionSource(provider);
        var trainingRoom = await source.GetAsync(36250, default);
        Assert.NotNull(trainingRoom);
        Assert.Contains(5000, trainingRoom.DungeonIds);
        Assert.True(trainingRoom.HasStartArea);
        Assert.True(trainingRoom.NoGiveupPenalty);
        var duplicateExempt = await source.GetAsync(25444, default);
        Assert.NotNull(duplicateExempt);
        Assert.True(duplicateExempt.NoGiveupPenalty);
        var ordinary = await source.GetAsync(15305, default);
        Assert.NotNull(ordinary);
        Assert.False(ordinary.NoGiveupPenalty);
    }
}
