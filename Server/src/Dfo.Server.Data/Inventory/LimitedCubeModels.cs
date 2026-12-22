using Dfo.Server.Data.World;

namespace Dfo.Server.Data.Inventory;

public enum LimitedCubeRejection
{
    None,
    NoSession,
    InvalidRequest,
    ItemUnavailable,
    MaterialUnavailable,
    UnsupportedContent,
}

/// <summary>Values staged within the command transaction; publish only after commit.</summary>
public sealed record LimitedCubeReceipt(
    SelectedSessionIdentity Session,
    BusinessSlot CubeSlot,
    BusinessSlot TargetSlot,
    int CubeItemId,
    int ResultItemId,
    ItemSnapshot? CubeRemaining,
    ItemSnapshot Target,
    IReadOnlyList<BusinessSlot> ChangedSlots,
    DateTimeOffset PreparedAt);

public sealed record LimitedCubeResult(LimitedCubeRejection Rejection, LimitedCubeReceipt? Receipt = null);
