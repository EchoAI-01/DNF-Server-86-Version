using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;

namespace Dfo.Server.Data.World;

/// <summary>Town presence and the skill refresh used by lucky-character on return.</summary>
public sealed record TownReturnView(TownParticipantEntryState Display, int ChannelId, SkillGroup SkillGroup,
    CharacterSkillsEntryState Skills, DateTimeOffset PreparedAt, bool IncludeEvents)
{
    public static TownReturnView From(SelectCharacterResult result) =>
        new(TownParticipantEntryState.From(result, result.Character.Position), result.World.Channel.ChannelId,
            result.World.Channel.SkillGroup, result.CharacterEntry.Skills, result.World.PreparedAt, result.Events is not null);
}
