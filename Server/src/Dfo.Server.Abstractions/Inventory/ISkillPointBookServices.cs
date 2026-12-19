using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

/// <summary>What using a legacy skill-point book adds to a character's shared bonus points.</summary>
public sealed record SkillPointBookGrant(int Sp, int Tp);

public interface ISkillPointBookRuleService
{
    /// <summary>
    /// The grant for an item id, or null when it is not one of the supported SP/TP books.
    /// </summary>
    SkillPointBookGrant? GrantFor(int itemId);
}

public interface ISkillPointBookDomainService
{
    /// <summary>
    /// Applies a supported skill-point book in the current item-use transaction. Null means the
    /// item is not a skill-point book and the caller may continue with its generic behavior.
    /// </summary>
    ValueTask<ItemUseApplication?> TryUseAsync(SelectedSessionIdentity session, BusinessSlot source,
        ItemReference item, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
}
