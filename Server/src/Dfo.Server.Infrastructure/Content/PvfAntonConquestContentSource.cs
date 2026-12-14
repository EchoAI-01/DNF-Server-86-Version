using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.World;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfAntonConquestContentSource(PvfArchiveProvider provider)
    : IAntonConquestContentSource, IContentWarmup
{
    private readonly Lazy<AntonConquestCatalog> catalog = new(() => Read(provider.Archive));

    public string Name => "anton-conquest";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(Read().Sequences.Length);

    public AntonConquestCatalog Read() => catalog.Value;

    internal static AntonConquestCatalog Read(PvfArchive archive)
    {
        const string path = "etc/sequential_dungeon_info.etc";
        if (archive.FindFile(path) < 0)
            return new([]);

        var dungeonPaths = PvfListFile.Paths(archive, "dungeon/dungeon.lst", prefix: "dungeon/");
        var stackablePaths = PvfListFile.Paths(archive, "stackable/stackable.lst", prefix: "stackable/");
        var sections = PvfDocument.Open(archive, path).Sections;
        var sequences = ImmutableArray.CreateBuilder<AntonConquestSequenceDefinition>();
        var seenKeys = new HashSet<int>();

        for (var i = 0; i < sections.Count; i++)
        {
            if (sections[i].Name != "[sequential dungeon]")
                continue;

            var groupKeyValues = ReadPositiveInts(sections[i], path);
            if (groupKeyValues.Count != 1)
                throw new InvalidDataException($"PVF '{path}': [sequential dungeon] requires a single positive group key.");
            var groupKey = groupKeyValues[0];
            var end = FindClosing(sections, i, "[/sequential dungeon]", path);
            if (!seenKeys.Add(groupKey))
                throw new InvalidDataException($"PVF '{path}': duplicate sequential dungeon group key {groupKey}.");

            var parsed = ParseSequence(archive, sections, i + 1, end, groupKey, dungeonPaths, stackablePaths, path);
            if (parsed is not null)
                sequences.Add(parsed);

            i = end;
        }

        return new(sequences.ToImmutable());
    }

    private static AntonConquestSequenceDefinition? ParseSequence(
        PvfArchive archive,
        IReadOnlyList<PvfSection> sections,
        int start,
        int end,
        int groupKey,
        IReadOnlyDictionary<int, string> dungeonPaths,
        IReadOnlyDictionary<int, string> stackablePaths,
        string path)
    {
        List<int> dungeonIds = [];
        List<int> monsterIds = [];
        var showIndividualProcess = false;
        List<int> entranceExcept = [];
        List<int> rewardable = [];
        List<int> alwaysVisible = [];
        List<int> rawClearRewards = [];

        for (var index = start; index < end; index++)
        {
            var section = sections[index];
            switch (section.Name)
            {
                case "[dungeon index check]":
                    dungeonIds.AddRange(ReadPositiveInts(section, path));
                    break;
                case "[monster index check]":
                    monsterIds.AddRange(ReadPositiveInts(section, path));
                    break;
                case "[show individual process]":
                    if (section.Values.Count != 0)
                        throw new InvalidDataException($"PVF '{path}': [show individual process] must be empty.");
                    showIndividualProcess = true;
                    break;
                case "[entrance except dungeon]":
                    entranceExcept.AddRange(ReadPositiveInts(section, path));
                    break;
                case "[rewardable dungeon index]":
                    rewardable.AddRange(ReadPositiveInts(section, path));
                    break;
                case "[always visible dungeon]":
                    alwaysVisible.AddRange(ReadPositiveInts(section, path));
                    break;
                case "[clear reward item]":
                    rawClearRewards.AddRange(ReadNonNegativeInts(section, path));
                    break;
            }
        }

        if (dungeonIds.Count == 0)
            return null;

        // Only Anton sequences (every member declares [anton dungeon]) belong to Anton Conquest.
        HashSet<byte>? commonDifficulties = null;
        foreach (var dungeonId in dungeonIds)
        {
            if (!dungeonPaths.TryGetValue(dungeonId, out var dungeonPath))
                return null;
            var dungeonDoc = PvfDocument.Open(archive, dungeonPath);
            if (!dungeonDoc.Sections.Any(section => section.Name == "[anton dungeon]"))
                return null;

            var designated = dungeonDoc.Sections
                .Where(section => section.Name == "[designate dungeon difficulty]")
                .SelectMany(section => section.Values)
                .Where(token => token.Kind == PvfTokenKind.Int32 && token.Value is >= 0 and <= 4)
                .Select(token => (byte)token.Value)
                .ToHashSet();
            if (designated.Count == 0)
                return null;

            if (commonDifficulties is null)
                commonDifficulties = designated;
            else
                commonDifficulties.IntersectWith(designated);
        }

        if (commonDifficulties is null || commonDifficulties.Count != 1)
            throw new InvalidDataException($"PVF '{path}': Anton sequence {groupKey} does not share one designated difficulty.");

        var difficulty = (DungeonDifficulty)commonDifficulties.Single();
        var dungeonSet = dungeonIds.ToImmutableHashSet();
        if (dungeonSet.Count != dungeonIds.Count)
            throw new InvalidDataException($"PVF '{path}': Anton sequence {groupKey} contains duplicate dungeons.");

        var entranceSet = entranceExcept.ToImmutableHashSet();
        var rewardableSet = rewardable.ToImmutableHashSet();
        var alwaysVisibleSet = alwaysVisible.ToImmutableHashSet();
        if (!entranceSet.IsSubsetOf(dungeonSet) || !rewardableSet.IsSubsetOf(dungeonSet) || !alwaysVisibleSet.IsSubsetOf(dungeonSet))
            throw new InvalidDataException($"PVF '{path}': Anton sequence {groupKey} references a dungeon outside [dungeon index check].");

        var rewardGroups = ParseRewardGroups(archive, stackablePaths, rawClearRewards, groupKey, path);
        return new AntonConquestSequenceDefinition(
            groupKey,
            showIndividualProcess,
            difficulty,
            [.. dungeonIds],
            monsterIds.ToImmutableHashSet(),
            entranceSet,
            rewardableSet,
            alwaysVisibleSet,
            rewardGroups);
    }

    private static ImmutableArray<AntonConquestRewardGroup> ParseRewardGroups(
        PvfArchive archive,
        IReadOnlyDictionary<int, string> stackablePaths,
        IReadOnlyList<int> rawValues,
        int groupKey,
        string path)
    {
        if (rawValues.Count == 0)
            return [];
        if (rawValues.Count % 3 != 0)
            throw new InvalidDataException($"PVF '{path}': sequence {groupKey} [clear reward item] must be weight/itemId/cardState triples.");

        var groups = ImmutableArray.CreateBuilder<AntonConquestRewardGroup>(rawValues.Count / 3);
        long totalOuterWeight = 0;
        for (var i = 0; i < rawValues.Count; i += 3)
        {
            var weight = rawValues[i];
            var rewardGroupItemId = rawValues[i + 1];
            var cardState = rawValues[i + 2];
            if (weight <= 0 || rewardGroupItemId <= 0 || cardState is < 0 or > byte.MaxValue)
                throw new InvalidDataException($"PVF '{path}': sequence {groupKey} has invalid clear reward group.");
            totalOuterWeight += weight;
            if (totalOuterWeight > int.MaxValue)
                throw new InvalidDataException($"PVF '{path}': sequence {groupKey} clear reward weights exceed Int32.");

            if (!stackablePaths.TryGetValue(rewardGroupItemId, out var stkPath))
                throw new InvalidDataException($"PVF '{path}': missing stackable {rewardGroupItemId} for sequence {groupKey}.");

            var stkDoc = PvfDocument.Open(archive, stkPath);
            var typeSection = stkDoc.Sections.FirstOrDefault(section => section.Name == "[stackable type]");
            if (typeSection is null || typeSection.Values.Count == 0 || !typeSection.Values[0].IsString
                || !string.Equals(archive.ResolveString(typeSection.Values[0].Value), "[upgradable legacy]", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"PVF '{stkPath}': expected [stackable type] [upgradable legacy].");

            var data = stkDoc.AtRoot().Read(PvfField.Int32List("[int data]"));
            if (data.Count == 0 || data.Count % 3 != 0)
                throw new InvalidDataException($"PVF '{stkPath}': [int data] must contain itemId/weight/count triples.");

            var entries = ImmutableArray.CreateBuilder<AntonConquestRewardEntry>(data.Count / 3);
            long totalInnerWeight = 0;
            for (var j = 0; j < data.Count; j += 3)
            {
                var itemId = data[j];
                var entryWeight = data[j + 1];
                var count = data[j + 2];
                if (itemId <= 0 || entryWeight <= 0 || count <= 0)
                    throw new InvalidDataException($"PVF '{stkPath}': invalid reward entry ({itemId}, {entryWeight}, {count}).");
                totalInnerWeight += entryWeight;
                if (totalInnerWeight > int.MaxValue)
                    throw new InvalidDataException($"PVF '{stkPath}': reward weights exceed Int32.");
                entries.Add(new(itemId, entryWeight, count));
            }

            groups.Add(new(weight, rewardGroupItemId, (byte)cardState, entries.ToImmutable()));
        }

        return groups.ToImmutable();
    }

    private static int FindClosing(IReadOnlyList<PvfSection> sections, int start, string closingTag, string path)
    {
        for (var i = start + 1; i < sections.Count; i++)
            if (sections[i].Name == closingTag)
                return i;
        throw new InvalidDataException($"PVF '{path}': unclosed {sections[start].Name}.");
    }

    private static List<int> ReadPositiveInts(PvfSection section, string path)
    {
        var values = new List<int>(section.Values.Count);
        foreach (var token in section.Values)
        {
            if (token.Kind != PvfTokenKind.Int32 || token.Value <= 0)
                throw new InvalidDataException($"PVF '{path}': {section.Name} expects positive integers.");
            values.Add(token.Value);
        }
        return values;
    }

    private static List<int> ReadNonNegativeInts(PvfSection section, string path)
    {
        var values = new List<int>(section.Values.Count);
        foreach (var token in section.Values)
        {
            if (token.Kind != PvfTokenKind.Int32 || token.Value < 0)
                throw new InvalidDataException($"PVF '{path}': {section.Name} expects non-negative integers.");
            values.Add(token.Value);
        }
        return values;
    }
}
