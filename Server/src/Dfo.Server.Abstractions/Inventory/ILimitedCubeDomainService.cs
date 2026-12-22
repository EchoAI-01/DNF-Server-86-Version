using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

/// <summary>Settles <c>CMD 0x0152 USE_LIMIT_CUBE</c> in the caller's transaction.</summary>
public interface ILimitedCubeDomainService
{
    ValueTask<LimitedCubeResult> UseAsync(SelectedSessionIdentity session, BusinessSlot cubeSlot,
        BusinessSlot targetSlot, int expectedTargetItemId, IEffectFootprintRecorder footprint,
        CancellationToken cancellationToken);
}
