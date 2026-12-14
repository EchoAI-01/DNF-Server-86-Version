using System.Collections.Immutable;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfAvatarCompoundDefinitionSource(PvfArchiveProvider provider,
    ICeraShopDefinitionSource items) : IAvatarCompoundDefinitionSource, Dfo.Server.Abstractions.Content.IContentWarmup
{
    private static readonly (string Pool, string Rate, string Equipment)[] Parts =
    [ ("hat", "hat", "hat avatar"), ("hair", "hair", "hair avatar"), ("face", "face", "face avatar"),
      ("neck", "neck", "breast avatar"), ("coat", "coat", "coat avatar"), ("pants", "pants", "pants avatar"),
      ("belt", "belt", "waist avatar"), ("shoes", "shoes", "shoes avatar") ];
    private readonly Lock gate = new();
    private readonly Dictionary<byte, AvatarCompoundDefinition?> cache = [];
    private IReadOnlyDictionary<int, string>? jobPaths;
    private readonly Dictionary<int, AvatarCompoundItemDefinition?> itemCache = [];
    private IReadOnlyDictionary<int, string>? stackables;
    private readonly Dictionary<(byte Job, int Item), AvatarConverterDefinition?> converters = [];

    public string Name => "avatar-compound";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int[] keys;
        // The job list is the archive's own (key = job + 1); each job's definition is bounded by it.
        lock (gate)
        {
            JobPathsIndex();
            stackables ??= PvfListFile.Paths(provider.Archive, "stackable/stackable.lst", prefix: "stackable/");
            keys = [.. jobPaths.Keys.Where(key => key is >= 1 and <= byte.MaxValue + 1)];
        }
        foreach (var key in keys) _ = ForJobAsync(checked((byte)(key - 1)), cancellationToken);
        return ValueTask.FromResult(keys.Length);
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(jobPaths))]
    private void JobPathsIndex()
    {
        jobPaths ??= PvfListFile.Paths(provider.Archive, "etc/compoundavatar.etc", prefix: "etc/");
    }

    public ValueTask<AvatarCompoundDefinition?> ForJobAsync(byte job, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            return ValueTask.FromResult(GetJob(job));
        }
    }

    private AvatarCompoundDefinition? GetJob(byte job)
    {
        if (cache.TryGetValue(job, out var definition)) return definition;
        JobPathsIndex();
        return cache[job] = jobPaths.TryGetValue(job + 1, out var path) ? Parse(path) : null;
    }

    public ValueTask<AvatarConverterDefinition?> ConverterAsync(byte job, int itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (!converters.TryGetValue((job, itemId), out var converter))
            {
                converter = ReadConverter(itemId, GetJob(job));
                converters.Add((job, itemId), converter);
            }
            return ValueTask.FromResult(converter);
        }
    }

    private AvatarConverterDefinition? ReadConverter(int itemId, AvatarCompoundDefinition? definition)
    {
        var archive = provider.Archive;
        stackables ??= PvfListFile.Paths(archive, "stackable/stackable.lst", prefix: "stackable/");
        if (!stackables.TryGetValue(itemId, out var path))
            return null;
        var declared = definition?.Converters.SingleOrDefault(x => x.ItemId == itemId);
        var actions = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.AtRoot().Sections
            .Where(section => section.Name == "[action type]").ToArray();
        if (actions is { Length: 0 }) return declared;
        if (actions is not { Length: 1 }) return null;
        var action = actions[0].Values;
        if (action.Count == 0 || !action[0].IsString || action.Skip(1).Any(t => t.Kind != PvfTokenKind.Int32))
            return null;

        // Package variants can declare the same category as the job table's canonical material.
        if (archive.ResolveString(action[0].Value) == "[bind cube]" && action.Count == 2)
        {
            var template = definition?.Converters.SingleOrDefault(x => x.Category == action[1].Value);
            if (template is null || declared is not null && declared.Category != template.Category)
                return null;
            return template with { ItemId = itemId };
        }
        if (declared is not null || archive.ResolveString(action[0].Value) != "[absolute bind cube]"
            || action.Count != 6 || action[2].Value != AvatarCompoundPlusInput.IngredientCount
            || action[3].Value is not (1 or 2) || action[4].Value != 0 || action[5].Value != 0)
            return null;
        var targets = ReadPlusRecipes(action[1].Value);
        return targets.Count == 0 ? null : new AbsoluteBindCubeDefinition(itemId, action[3].Value, targets);
    }

    private Dictionary<QuestJobRequirement, IReadOnlyDictionary<string, int>> ReadPlusRecipes(int recipeId)
    {
        var archive = provider.Archive;
        var targets = new Dictionary<QuestJobRequirement, IReadOnlyDictionary<string, int>>();
        var index = archive.FindFile("etc/chn_absolute_bind_cube.etc");
        if (index < 0 || !archive.GetEntry(index).IsScript)
            return targets;
        var reader = archive.OpenScript(index);
        while (reader.Read(out var token))
        {
            if (!Is(token, "[absolute bind cube]") || !reader.Read(out var key)
                || key.Kind != PvfTokenKind.Int32 || key.Value != recipeId)
                continue;
            if (!reader.Read(out var kind) || !Is(kind, "[absolute bind plus rare]"))
                return [];
            while (reader.Read(out var job) && !Is(job, "[/absolute bind plus rare]") && !Is(job, "[/absolute bind cube]"))
            {
                if (!job.IsString)
                    return [];
                var family = ArchiveJobFamilyTokens.Resolve(archive.ResolveString(job.Value));
                var parts = new Dictionary<string, int>();
                for (var i = 0; i < Parts.Length; i++)
                {
                    if (!reader.Read(out var part) || !part.IsString || !reader.Read(out var id)
                        || id.Kind != PvfTokenKind.Int32 || id.Value <= 0)
                        return [];
                    var equipment = Array.Find(Parts, row => row.Pool == archive.ResolveString(part.Value)).Equipment;
                    if (equipment is null || !parts.TryAdd(equipment, id.Value))
                        return [];
                }
                if (family is not (QuestJobRequirement.Unrecognized or QuestJobRequirement.Any)
                    && !targets.TryAdd(family, parts))
                    return [];
            }
            return targets;
        }
        return targets;

        bool Is(PvfToken token, string value) => token.IsString && archive.ResolveString(token.Value) == value;
    }

    private AvatarCompoundDefinition? Parse(string path)
    {
        var archive = provider.Archive;
        var sections = (PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.Sections ?? []);
        var normal = Ints("[grade]"); var advanced = Ints("[upper grade]");
        if (normal.Length != 1 || advanced.Length != 1 || normal[0] < 1 || advanced[0] <= normal[0]) return null;
        var converters = ImmutableArray.CreateBuilder<BindCubeDefinition>();
        var parameters = PvfDocument.TryOpen(archive, "etc/serverparameter.etc", PvfPreamble.Ignore);
        AddConverter(0, "[material]", null);
        AddConverter(1, "[material_upper]", "[upper bind cube rate bonus]");
        AddConverter(5, "[material_master]", "[master bind cube rate bonus]");
        if (converters.Select(x => x.ItemId).Distinct().Count() != converters.Count) return null;

        void AddConverter(byte category, string tag, string? bonusTag)
        {
            var values = Ints(tag);
            if (values.Length != 3 || values[0] != 1 || values[1] <= 0 || values[2] <= 0) return;
            var bonus = 0;
            if (bonusTag is not null)
            {
                var rows = parameters?.Sections.Where(s => s.Name == bonusTag).ToArray();
                if (rows is not { Length: 1 } || rows[0].Values.Count != 1
                    || rows[0].Values[0].Kind != PvfTokenKind.Int32 || rows[0].Values[0].Value is < 0 or > 10000)
                    return;
                bonus = rows[0].Values[0].Value;
            }
            converters.Add(new(values[1], values[2], category, bonus));
        }

        var parts = ImmutableArray.CreateBuilder<AvatarCompoundPart>();
        foreach (var (pool, rate, equipment) in Parts)
        {
            var values = Ints($"[{pool} avatar]");
            if (values.Length < 3 || values[0] < 0 || values[0] > (values.Length - 1) / 2
                || (values.Length - 1) % 2 != 0) return null;
            var rare = ImmutableArray.CreateBuilder<AvatarCompoundWeightedItem>();
            var upper = ImmutableArray.CreateBuilder<AvatarCompoundWeightedItem>();
            for (var i = 1; i < values.Length; i += 2)
            {
                if (values[i] <= 1 || values[i + 1] <= 0) return null;
                (i <= values[0] * 2 ? rare : upper).Add(new(values[i], values[i + 1]));
            }
            var r = Rate("[rare rate]", rate); var u = Rate("[upper rare rate]", rate);
            if (r is < 0 or > 10000 || u is < 0 or > 10000 || upper.Count == 0) return null;
            parts.Add(new(equipment, r, u, rare.ToImmutable(), upper.ToImmutable()));
        }
        return new(normal[0], advanced[0], converters.ToImmutable(), parts.ToImmutable());

        int[] Ints(string tag)
        {
            var rows = sections.Where(s => s.Name == tag).ToArray();
            return rows.Length == 1 && rows[0].Values.All(t => t.Kind == PvfTokenKind.Int32)
                ? rows[0].Values.Select(t => t.Value).ToArray() : [];
        }
        int Rate(string tag, string name)
        {
            var rows = sections.Where(s => s.Name == tag).ToArray();
            if (rows.Length != 1 || rows[0].Values.Count % 2 != 0) return -1;
            var values = rows[0].Values; var found = -1;
            for (var i = 0; i < values.Count; i += 2)
            {
                if (!values[i].IsString || values[i + 1].Kind != PvfTokenKind.Int32) return -1;
                if (archive.ResolveString(values[i].Value) != name) continue;
                if (found != -1) return -1;
                found = values[i + 1].Value;
            }
            return found;
        }
    }

    public async ValueTask<AvatarCompoundItemDefinition?> ItemAsync(int itemId, CancellationToken ct)
    {
        lock (gate) if (itemCache.TryGetValue(itemId, out var cached)) return cached;
        var item = await items.GetItemAsync(itemId, ct).ConfigureAwait(false);
        AvatarCompoundItemDefinition? result = null;
        if (item is { Kind: CeraShopItemKind.Avatar, Avatar: { } avatar })
        {
            var document = PvfDocument.Open(provider.Archive, item.Source).AtRoot();
            var grade = document.Read(PvfField.Int32("[grade]", optional: true));
            var sections = (PvfDocument.TryOpen(provider.Archive, item.Source, PvfPreamble.Ignore)?.Sections ?? []);
            var permanent = sections.All(s => s.Name is not ("[usable period]" or "[expiration date]")
                || s.Values.Count == 1 && s.Values[0].Kind == PvfTokenKind.Int32 && s.Values[0].Value == 0);
            var jobs = document.TryRead(PvfField.Strings("[usable job]", optional: true), out var names)
                ? PvfItemUseRuleDefinitionSource.ProjectJobs(names) : ItemJobRestriction.Any;
            var level = document.Read(PvfField.Int32("[minimum level]", optional: true));
            if (grade > 0 && jobs.IsValid && level >= 0) result = new(itemId, avatar.EquipmentType.Trim('[', ']'), grade,
                avatar.SelectableAbilities, permanent, item.Sealed) { Jobs = jobs, MinimumLevel = level };
        }
        lock (gate) { itemCache.TryAdd(itemId, result); return itemCache[itemId]; }
    }
}
