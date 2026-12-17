using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.World;

public sealed record QuestEnemyDropRequest(
    QuestEnemyType EnemyType, int EnemyCode, int InstanceId,
    int DungeonId, DungeonDifficulty Difficulty, int Seed, int PositionX, int PositionY, int MapId)
{
    public static QuestEnemyDropRequest FromMonster(MonsterDropRequest request) => new(
        request.Context.SourceType switch
        {
            IndependentDropSourceType.Monster => QuestEnemyType.Monster,
            IndependentDropSourceType.APC => QuestEnemyType.APC,
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        },
        request.MonsterCode, request.ActorSequence, request.Context.DungeonId,
        request.Context.Difficulty, request.Context.Seed,
        request.Context.Cell.X, request.Context.Cell.Y, request.Context.MapId);
}

public interface IQuestEnemyDropDomainService
{
    ValueTask<IReadOnlyList<RolledDrop>> DrawAsync(
        QuestEnemyDropRequest request, MonsterDropParticipant participant, CancellationToken cancellationToken);

    /// <summary>Draws for each enemy in order, against one reading of the participant's quest facts.</summary>
    /// <remarks>A room draws for every breakable it holds; drawn one enemy at a time, the
    /// participant's bag and quests were read again for each of them.</remarks>
    async ValueTask<IReadOnlyList<IReadOnlyList<RolledDrop>>> DrawEachAsync(
        IReadOnlyList<QuestEnemyDropRequest> requests, MonsterDropParticipant participant,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var drawn = new IReadOnlyList<RolledDrop>[requests.Count];
        for (var index = 0; index < requests.Count; index++)
            drawn[index] = await DrawAsync(requests[index], participant, cancellationToken).ConfigureAwait(false);
        return drawn;
    }
}
