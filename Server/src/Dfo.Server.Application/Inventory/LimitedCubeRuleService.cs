using Dfo.Server.Abstractions.Content;
using ContentResult = Dfo.Server.Abstractions.Content.LimitedCubeResult;

namespace Dfo.Server.Application.Inventory;

internal interface ILimitedCubeRuleService
{
    ValueTask<LimitedCubeDefinition?> DefinitionAsync(int cubeItemId, CancellationToken cancellationToken);

    bool AllowsTarget(LimitedCubeDefinition definition, int targetItemId);

    /// <summary>The weighted result chosen by <paramref name="seed"/>; null when the declaration has no weight.</summary>
    ContentResult? Draw(LimitedCubeDefinition definition, long seed);
}

/// <summary>
/// The archive's limited-cube declarations, read and decided in one place: which targets a cube may
/// change and which weighted result a draw selects. The domain supplies the session, inventory
/// facts and the random seed; it does not interpret the archive.
/// </summary>
internal sealed class LimitedCubeRuleService(ILimitedCubeDefinitionSource definitions) : ILimitedCubeRuleService
{
    public ValueTask<LimitedCubeDefinition?> DefinitionAsync(int cubeItemId, CancellationToken cancellationToken) =>
        definitions.FindAsync(cubeItemId, cancellationToken);

    public bool AllowsTarget(LimitedCubeDefinition definition, int targetItemId) =>
        definition.TargetItemIds.Contains(targetItemId) && definition.Results.Count > 0;

    public ContentResult? Draw(LimitedCubeDefinition definition, long seed)
    {
        var total = definition.Results.Sum(result => (long)result.Weight);
        if (total <= 0) return null;
        var roll = seed % total;
        if (roll < 0) roll = -roll;
        foreach (var result in definition.Results)
        {
            if (roll < result.Weight) return result;
            roll -= result.Weight;
        }
        return definition.Results[^1];
    }
}
