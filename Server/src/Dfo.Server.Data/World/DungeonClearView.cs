using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;

namespace Dfo.Server.Data.World;

/// <summary>Time for reward item frames and the honor fallback when a clear grants no experience.</summary>
public sealed record DungeonClearView(DateTimeOffset PreparedAt, AccountHonorLevel Honor)
{
    public static DungeonClearView From(SelectCharacterResult view) =>
        new(view.World.PreparedAt, view.CharacterEntry.Public.Honor);
}
