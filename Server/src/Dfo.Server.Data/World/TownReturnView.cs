using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;

namespace Dfo.Server.Data.World;

/// <summary>What returning a character to town needs of its view.</summary>
/// <remarks>
/// How the character is drawn, which channel it stands on and when the view was read. A return
/// sends the character its own town and shows it to the town; neither carries its bag, quests or
/// account, so those are not read for it. A participant that needs more reads it itself.
/// </remarks>
/// <param name="Display">The character as others draw it; its spawn is the channel's for its position.</param>
/// <param name="IncludeEvents">Whether managed events add their frames after the return.</param>
public sealed record TownReturnView(
    TownParticipantEntryState Display,
    int ChannelId,
    SkillGroup SkillGroup,
    DateTimeOffset PreparedAt,
    bool IncludeEvents)
{
    public static TownReturnView From(SelectCharacterResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new(result.ToParticipant(), result.World.Channel.ChannelId, result.World.Channel.SkillGroup,
            result.World.PreparedAt, result.Events is not null);
    }
}
