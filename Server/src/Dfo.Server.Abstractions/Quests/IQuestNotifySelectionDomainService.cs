using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Quests;

/// <summary>
/// Validates and replaces a character's tracked quest-notification slots.
/// </summary>
public interface IQuestNotifySelectionDomainService
{
    /// <summary>A21 quest tracker UI limit (RVA <c>0x02121900</c>) and <c>SELECT_CHARACTER</c> ACK fixed slot count.</summary>
    const int MaxSlots = 4;

    /// <summary>
    /// Replaces the character's tracked quest list in slot order when every quest ID is valid and defined.
    /// Returns <c>false</c> without mutating storage when the selection violates slot, uniqueness, or archive rules.
    /// </summary>
    ValueTask<bool> SaveAsync(
        AccountId accountId,
        CharacterId characterId,
        IReadOnlyList<int> questIds,
        CancellationToken cancellationToken);
}
