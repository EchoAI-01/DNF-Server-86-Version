using System.Collections.Frozen;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfCreatureGrowthSource(PvfArchiveProvider provider) : ICreatureGrowthSource, IContentWarmup
{
    public string Name => "creature-growth";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(rules.Value.Count);

    private readonly Lazy<FrozenDictionary<Key, CreatureGrowthRule>> rules = new(() => Load(provider));
    private readonly record struct Key(int Group, int Material, int Pet, CreatureGrowthKind Kind);

    public CreatureGrowthRule? Find(int group, int material, int pet, CreatureGrowthKind kind) =>
        rules.Value.GetValueOrDefault(new(group, material, pet, kind));

    private static FrozenDictionary<Key, CreatureGrowthRule> Load(PvfArchiveProvider provider)
    {
        var rows = new Dictionary<Key, CreatureGrowthRule>();
        var document = PvfDocument.TryOpen(provider.Archive, "creature/common/creaturegroup.cre", PvfPreamble.Ignore);
        if (document is null) return rows.ToFrozenDictionary();
        int group = 0, material = 0;
        CreatureGrowthKind kind = default;
        foreach (var section in document.Sections)
        {
            switch (section.Name)
            {
                case "[creature growth group]":
                    group = section.Values is [{ Kind: PvfTokenKind.Int32, Value: > 0 } id] ? id.Value : 0;
                    material = 0;
                    break;
                case "[/creature growth group]":
                    group = material = 0;
                    break;
                case "[convert type]":
                    material = 0;
                    if (section.Values is [{ Kind: PvfTokenKind.Int32, Value: >= 1 and <= 4 } type,
                        { Kind: PvfTokenKind.Int32, Value: > 0 } item])
                    {
                        kind = (CreatureGrowthKind)type.Value;
                        material = item.Value;
                    }
                    break;
                case "[/convert type]":
                    material = 0;
                    break;
                case "[convert info]" when group > 0 && material > 0:
                    AddRow(section.Values, group, material, kind, rows);
                    break;
            }
        }
        return rows.ToFrozenDictionary();
    }

    private static void AddRow(IReadOnlyList<PvfToken> values, int group, int material, CreatureGrowthKind kind,
        Dictionary<Key, CreatureGrowthRule> rows)
    {
        if (values.Count < 3 || values.Any(t => t.Kind != PvfTokenKind.Int32 || t.Value <= 0))
            throw new InvalidDataException("Invalid creature growth row.");
        var row = values.Select(t => t.Value).ToArray();
        int[] sources = [row[1]], targets = row[2..], weights = [];
        switch (kind)
        {
            case CreatureGrowthKind.Fixed when targets.Length != 1:
                throw new InvalidDataException("Expected one creature growth target.");
            case CreatureGrowthKind.ChangeAttribute:
                sources = targets = row[1..];
                break;
            case CreatureGrowthKind.Reroll:
                // cost, first eligible model, N outcomes (also eligible models), N weights.
                if (row.Length < 6 || row.Length % 2 != 0)
                    throw new InvalidDataException("Invalid creature growth pool.");
                var split = 2 + (row.Length - 2) / 2;
                sources = row[1..split];
                targets = row[2..split];
                weights = row[split..];
                if (weights.Sum(x => (long)x) != 10000)
                    throw new InvalidDataException("Invalid creature growth weights.");
                break;
        }
        var rule = new CreatureGrowthRule(kind, row[0], [.. targets], [.. weights]);
        foreach (var source in sources)
            if (!rows.TryAdd(new(group, material, source, kind), rule))
                throw new InvalidDataException("Ambiguous creature growth row.");
    }
}
