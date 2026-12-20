using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Quests;

/// <summary>
/// Validates and replaces a character's quest tracker selections in slot order.
/// </summary>
internal sealed class QuestNotifySelectionDomainService(
    ICharacterQuestLogDomainService logs,
    IQuestDefinitionDomainService definitions) : IQuestNotifySelectionDomainService
{
    public async ValueTask<bool> SaveAsync(
        AccountId accountId,
        CharacterId characterId,
        IReadOnlyList<int> questIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(questIds);
        if (questIds.Count > IQuestNotifySelectionDomainService.MaxSlots)
            return false;

        var seen = new HashSet<int>(questIds.Count);
        foreach (var questId in questIds)
        {
            if (questId <= 0 || !seen.Add(questId))
                return false;
            if (await definitions.FindAsync(questId, cancellationToken).ConfigureAwait(false) is null)
                return false;
        }

        await logs.LogOf(accountId, characterId)
            .TrackAsync(questIds, cancellationToken)
            .ConfigureAwait(false);
        return true;
    }
}
