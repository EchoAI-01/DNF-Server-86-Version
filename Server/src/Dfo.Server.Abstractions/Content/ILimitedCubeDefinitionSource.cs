namespace Dfo.Server.Abstractions.Content;

/// <summary>One limited-cube declaration: which targets it may change, what it costs, and what it may produce.</summary>
public sealed record LimitedCubeDefinition(
    int CubeItemId,
    IReadOnlyList<int> TargetItemIds,
    IReadOnlyList<LimitedCubeCost> Costs,
    IReadOnlyList<LimitedCubeResult> Results);

public sealed record LimitedCubeCost(int ItemId, int Count);

public sealed record LimitedCubeResult(int ItemId, int Count, int Weight);

public interface ILimitedCubeDefinitionSource
{
    ValueTask<LimitedCubeDefinition?> FindAsync(int cubeItemId, CancellationToken cancellationToken);
}
