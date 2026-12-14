namespace Dfo.Server.Abstractions.Content;

public interface IEmblemDefinitionSource
{
    IEnumerable<int> CompoundBoosters { get; }
    ValueTask<IReadOnlyList<int>?> FindConverterGradesAsync(int itemId, CancellationToken ct);
    int? FindCompoundBooster(int grade, int count);
    ValueTask<int?> FindEmblemGradeAsync(int itemId, CancellationToken ct);
    ValueTask<int?> FindCollectorGradeAsync(int itemId, CancellationToken ct);
}
