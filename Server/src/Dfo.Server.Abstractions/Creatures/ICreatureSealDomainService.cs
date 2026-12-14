using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Creatures;

public sealed record CreatureSealReceipt(
    SelectedSessionIdentity Session,
    BusinessSlot ToolSlot,
    BusinessSlot CreatureSlot,
    BusinessSlot CapsuleSlot,
    int ToolItemId,
    int RemainingTools,
    int CreatureItemId,
    int CapsuleItemId,
    ItemSnapshot? ToolAfter,
    ItemSnapshot CapsuleAfter,
    IReadOnlyList<CharacterPetRuntimeState> Pets,
    DateTimeOffset PreparedAt);

public sealed record CreatureSealOutcome(
    CreatureSealRejection Rejection,
    CreatureSealReceipt? Receipt = null)
{
    public bool Succeeded => Rejection == CreatureSealRejection.None && Receipt is not null;
}

public interface ICreatureSealDomainService
{
    ValueTask<CreatureSealOutcome> SealAsync(
        SelectedSessionIdentity session,
        BusinessSlot toolSlot,
        BusinessSlot creatureSlot,
        int expectedCreatureItemId,
        CancellationToken cancellationToken);
}
