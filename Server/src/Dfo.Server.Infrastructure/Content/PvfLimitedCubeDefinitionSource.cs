using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Reads the archive's <c>[upgrade limit cube info]</c> declarations.</summary>
internal sealed class PvfLimitedCubeDefinitionSource(PvfArchiveProvider provider)
    : ILimitedCubeDefinitionSource, IContentWarmup
{
    private static readonly PvfField<IReadOnlyList<int>> TargetField = PvfField.Int32List("[A condition item]", optional: true);
    private static readonly PvfField<IReadOnlyList<int>> CostField = PvfField.Int32List("[B condition item]", optional: true);
    private static readonly PvfField<IReadOnlyList<int>> ResultField = PvfField.Int32List("[result item]", optional: true);

    private readonly Lock gate = new();
    private readonly Dictionary<int, LimitedCubeDefinition?> cache = [];
    private Dictionary<int, string>? paths;
    private IReadOnlyDictionary<int, string>? stackables;

    public string Name => "limited-cube";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            EnsurePaths();
            return ValueTask.FromResult(paths!.Count);
        }
    }

    public ValueTask<LimitedCubeDefinition?> FindAsync(int cubeItemId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            EnsurePaths();
            if (cache.TryGetValue(cubeItemId, out var cached)) return ValueTask.FromResult(cached);
            if (!stackables!.TryGetValue(cubeItemId, out var path))
                return ValueTask.FromResult<LimitedCubeDefinition?>(null);
            LimitedCubeDefinition? definition;
            try { definition = Read(cubeItemId, path); }
            catch (Exception error) when (error is InvalidDataException or ArgumentException) { definition = null; }
            cache[cubeItemId] = definition;
            return ValueTask.FromResult(definition);
        }
    }

    private LimitedCubeDefinition? Read(int cubeItemId, string path)
    {
        var document = PvfDocument.TryOpen(provider.Archive, path, PvfPreamble.Ignore);
        if (document is null || !document.TryRead(TargetField, out var targets)
            || !document.TryRead(CostField, out var costs)
            || !document.TryRead(ResultField, out var results)) return null;
        if (targets.Count == 0 || targets.Count % 2 != 0
            || costs.Count == 0 || costs.Count % 2 != 0
            || results.Count == 0 || results.Count % 3 != 0) return null;

        var targetIds = new List<int>(targets.Count / 2);
        for (var index = 0; index < targets.Count; index += 2)
        {
            if (targets[index] <= 0 || targets[index + 1] != 1) return null;
            targetIds.Add(targets[index]);
        }
        var costList = new List<LimitedCubeCost>(costs.Count / 2);
        for (var index = 0; index < costs.Count; index += 2)
        {
            if (costs[index] <= 0 || costs[index + 1] <= 0) return null;
            costList.Add(new(costs[index], costs[index + 1]));
        }
        var resultList = new List<LimitedCubeResult>(results.Count / 3);
        for (var index = 0; index < results.Count; index += 3)
        {
            if (results[index] <= 0 || results[index + 1] <= 0 || results[index + 2] <= 0) return null;
            resultList.Add(new(results[index], results[index + 1], results[index + 2]));
        }
        return new(cubeItemId, targetIds, costList, resultList);
    }

    private void EnsurePaths()
    {
        if (paths is not null) return;
        stackables = PvfListFile.Paths(provider.Archive, "stackable/stackable.lst", PvfListDuplicates.First, "stackable/");
        paths = stackables.ToDictionary(pair => pair.Key, pair => pair.Value);
    }
}
