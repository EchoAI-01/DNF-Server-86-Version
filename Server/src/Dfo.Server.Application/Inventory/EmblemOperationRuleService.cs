using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class EmblemOperationRuleService(IEmblemDefinitionSource emblems,
    IPackageOpeningRuleService packages, IItemSocketDefinitionSource sockets)
{
    private Dictionary<(int Grade, ushort Sockets), int[]>? conversionPools;

    // The same-version reference uses five percent. PVF declares the upgrade, but no conversion rate.
    internal static int ConversionGrade(int grade, int percentile) => grade == 2 && percentile < 5 ? 3 : grade;

    public async ValueTask<OpeningReward?> DrawConversionAsync(int boxId, int emblemId, int seed, CancellationToken ct)
    {
        if (await emblems.FindConverterGradesAsync(boxId, ct).ConfigureAwait(false) is not { } allowed
            || await GradeAsync(emblemId, ct).ConfigureAwait(false) is not { } grade || !allowed.Contains(grade))
            return null;
        var color = await sockets.EmblemTypesAsync(emblemId, ct).ConfigureAwait(false);
        if (color == 0) return null;

        var pools = Volatile.Read(ref conversionPools);
        if (pools is null)
        {
            var built = await BuildConversionPoolsAsync(ct).ConfigureAwait(false);
            if (built is null) return null;
            pools = Interlocked.CompareExchange(ref conversionPools, built, null) ?? built;
        }
        var random = new Random(seed);
        var target = ConversionGrade(grade, random.Next(100));
        return pools.TryGetValue((target, color), out var choices)
            ? new OpeningReward(choices[random.Next(choices.Length)], 1) : null;
    }

    private async ValueTask<Dictionary<(int Grade, ushort Sockets), int[]>?> BuildConversionPoolsAsync(CancellationToken ct)
    {
        // Positive recipe weights establish eligibility only. Each template gets one chance per exact socket mask.
        var ids = new HashSet<int>();
        foreach (var booster in emblems.CompoundBoosters)
        {
            var definition = await CompoundDefinitionAsync(booster, ct).ConfigureAwait(false);
            if (definition is null) return null;
            foreach (var choice in definition.Pools[0].Choices)
                if (choice is { Weight: > 0, Reward.Count: > 0, Reward.ItemId: > 0 })
                    ids.Add(choice.Reward.ItemId);
        }

        var candidates = new List<(int Grade, ushort Sockets, int Id)>();
        foreach (var id in ids)
        {
            if (await GradeAsync(id, ct).ConfigureAwait(false) is not { } grade) continue;
            var color = await sockets.EmblemTypesAsync(id, ct).ConfigureAwait(false);
            if (color != 0) candidates.Add((grade, color, id));
        }
        return candidates.GroupBy(x => (x.Grade, x.Sockets))
            .ToDictionary(group => group.Key, group => group.Select(x => x.Id).Order().ToArray());
    }

    public ValueTask<int?> GradeAsync(int itemId, CancellationToken ct) =>
        emblems.FindEmblemGradeAsync(itemId, ct);

    public async ValueTask<OpeningReward?> DrawAsync(int grade, int count, int seed, CancellationToken ct)
    {
        if (emblems.FindCompoundBooster(grade, count) is not { } booster)
            return null;

        try
        {
            var definition = await CompoundDefinitionAsync(booster, ct).ConfigureAwait(false);
            if (definition is null) return null;
            var rewards = packages.Roll(definition, OpeningDraw.Plain, seed);
            return rewards is [var reward] ? reward : null;
        }
        catch (OpeningRejectedException)
        {
            return null;
        }
    }

    private async ValueTask<OpeningPackageDefinition?> CompoundDefinitionAsync(int booster, CancellationToken ct)
    {
        try
        {
            var definition = await packages.DefinitionAsync(booster, OpeningPackageKind.Package, ct).ConfigureAwait(false);
            return definition is { Kind: OpeningPackageKind.Package, FixedRewards.IsEmpty: true,
                Pools: [{ Draws: 1, Job: null }] } ? definition : null;
        }
        catch (OpeningRejectedException)
        {
            return null;
        }
    }

    public async ValueTask<EmblemOperationRejection?> RejectCollectionAsync(int boxId, ItemSnapshot target,
        CancellationToken ct)
    {
        if (await emblems.FindCollectorGradeAsync(boxId, ct).ConfigureAwait(false) is not { } grade)
            return EmblemOperationRejection.Invalid;
        if (target.EmblemSocketCount != 2 || target.EmblemId1 <= 0 || target.EmblemId2 <= 0)
            return EmblemOperationRejection.EmptySockets;

        var first = await GradeAsync(target.EmblemId1, ct).ConfigureAwait(false);
        var second = await GradeAsync(target.EmblemId2, ct).ConfigureAwait(false);
        if (first != second) return EmblemOperationRejection.DifferentGrades;
        return first == grade ? null : EmblemOperationRejection.Invalid;
    }

    public static bool IsAvailable(ItemSnapshot item, DateTimeOffset now) =>
        !item.IsMirror && item.EquipmentLockId == 0 && item.SortLockFlag == 0 && !item.Lifetime.IsExpired(now);
}
