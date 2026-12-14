using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Abstractions.Creatures;

public enum CreatureSealRejection
{
    None,
    NoSession,
    InvalidRequest,
    InvalidTool,
    InvalidCreature,
    EquippedCreature,
    Locked,
    Expired,
    UnsupportedCreature,
    NoSpace,
}

public sealed record CreatureSealPlan(
    int CapsuleItemId,
    ItemPlacement CapsulePlacement,
    byte CapsuleAttribute);

public sealed record CreatureSealDecision(
    CreatureSealRejection Rejection,
    CreatureSealPlan? Plan = null)
{
    public bool Allowed => Rejection == CreatureSealRejection.None && Plan is not null;
}

public interface ICreatureSealRuleService
{
    bool IsSealTool(int itemId);
    ValueTask<CreatureSealDecision> EvaluateAsync(
        ItemSnapshot tool,
        ItemSnapshot creature,
        BusinessSlot creatureSlot,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}
