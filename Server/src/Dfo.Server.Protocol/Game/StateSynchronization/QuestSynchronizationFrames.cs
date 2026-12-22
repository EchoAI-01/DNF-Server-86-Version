namespace Dfo.Server.Protocol.Game.StateSynchronization;

internal static class QuestSynchronizationFrames
{
    public static void Append(
        ICollection<IGameServerMessage> frames,
        AcceptedQuestProgressMessage? progress,
        QuestVisibilityMessage? visibility)
    {
        // A21 recalculates clear-quest dependencies on 0x0164 using the active list from 0x023F.
        if (progress is not null) frames.Add(progress);
        if (visibility is not null) frames.Add(visibility);
    }
}
