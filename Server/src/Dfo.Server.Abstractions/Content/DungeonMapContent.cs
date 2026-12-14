namespace Dfo.Server.Abstractions.Content;

public enum DungeonMapKind : byte { Normal, Boss, Dummy }

/// <summary>The first MAP greed token is its pattern; the second is its allowed entrance mask.</summary>
public readonly record struct DungeonMapConnection(
    DungeonPathDirection Pattern, DungeonPathDirection Entrances);

public sealed record DungeonMapDefinition(
    int MapId,
    IReadOnlyList<int> DungeonIds,
    DungeonMapKind Kind,
    IReadOnlyList<DungeonMapConnection> Connections,
    bool HasStartArea)
{
    /// <summary>
    /// Codes of the map's <c>[monster condition]</c> rows: the conditional monsters a dungeon's
    /// <c>[boss room entrance condition]</c> may place in this room.
    /// </summary>
    public IReadOnlyList<int> ConditionalMonsterCodes { get; init; } = [];

    /// <summary>
    /// Whether this map exempts runs from give-up failure weakness, from <c>[Use GiveUpPenalty]</c>.
    /// In the archive, 10,287 of 10,307 maps omit the tag and all 20 maps that declare it write
    /// <c>1</c> (PoongjinTrainingRoom 5000, Grenselos 2000, Incubating 8013, chn_Destroy_Dungeon 3524,
    /// ActionServer_Tutorial 7513/7514).
    /// </summary>
    public bool NoGiveupPenalty { get; init; }
}

public interface IDungeonMapDefinitionSource
{
    ValueTask<DungeonMapDefinition?> GetAsync(int mapId, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<DungeonMapDefinition>> ListForDungeonAsync(
        int dungeonId, CancellationToken cancellationToken);
}
