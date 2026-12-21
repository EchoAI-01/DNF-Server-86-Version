using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.MonsterDeath;

namespace Dfo.Server.Protocol.Game;

internal static class GameExperienceDelivery
{
    public static IGameServerMessage Notification(ExperienceAward award, CharacterSkillProtocolMirrorState points) =>
        new ExperienceNotification(award.Level, award.NotificationTotal, points,
            award.Honor, ExperienceBonusLines.Of(award), GrowthCapsuleExperience: award.GrowthCapsuleExperience);

    /// <summary>
    /// The current totals when nothing was awarded: a stat item that changes SP still has to send
    /// the authoritative level and experience the client shows beside the skill window.
    /// </summary>
    public static IGameServerMessage CurrentState(CharacterProgressionState progress,
        CharacterSkillProtocolMirrorState points, AccountHonorLevel honor, uint growthCapsuleExperience) =>
        new ExperienceNotification(progress.Level, progress.Experience, points, honor, ExperienceBonusLines.None,
            GrowthCapsuleExperience: growthCapsuleExperience);
}
