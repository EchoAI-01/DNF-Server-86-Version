using System.Collections.Frozen;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Loads A21 creature sealing capsule tables from PVF.</summary>
/// <remarks>
/// A21 ClientStatic (VA <c>0x01511ABF</c>, <c>0x01511ADC</c>, <c>0x0290FE60</c>):
/// <c>etc/chn_creaturecapsule.etc</c> maps sealable creatures for ordinary seal tools,
/// and <c>etc/chn_creaturecapsuleforpackage.etc</c> maps sealable creatures for the package/sacred seal tool.
/// </remarks>
internal sealed class PvfCreatureCapsuleDefinitionSource(PvfArchiveProvider provider)
    : ICreatureCapsuleDefinitionSource, IContentWarmup
{
    private const string NormalTablePath = "etc/chn_creaturecapsule.etc";
    private const string PackageTablePath = "etc/chn_creaturecapsuleforpackage.etc";

    private static readonly PvfField<IReadOnlyList<int>> CreatureCapsuleField =
        PvfField.Int32List("[creature capsule]");

    private readonly Lock gate = new();
    private CreatureCapsuleTables? tables;

    public string Name => "creature-capsule-tables";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var loaded = Load();
        return ValueTask.FromResult(loaded.NormalCapsules.Count + loaded.PackageCapsules.Count);
    }

    public ValueTask<CreatureCapsuleTables> GetAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Load());
    }

    private CreatureCapsuleTables Load()
    {
        if (tables is not null) return tables;
        lock (gate)
        {
            return tables ??= new CreatureCapsuleTables(
                ReadTable(provider.Archive, NormalTablePath),
                ReadTable(provider.Archive, PackageTablePath));
        }
    }

    private static FrozenDictionary<int, int> ReadTable(PvfArchive archive, string path)
    {
        var document = PvfDocument.Open(archive, path);
        var values = document.Read(CreatureCapsuleField);
        if (values.Count == 0 || values.Count % 2 != 0)
            throw new InvalidDataException($"PVF '{path}': [creature capsule] requires non-empty integer pairs.");

        var map = new Dictionary<int, int>(values.Count / 2);
        for (var i = 0; i < values.Count; i += 2)
        {
            var creatureItemId = values[i];
            var capsuleItemId = values[i + 1];
            if (creatureItemId <= 0 || capsuleItemId <= 0)
                throw new InvalidDataException($"PVF '{path}': invalid creature capsule pair ({creatureItemId}, {capsuleItemId}) at index {i}.");
            if (!map.TryAdd(creatureItemId, capsuleItemId))
                throw new InvalidDataException($"PVF '{path}': duplicate creature item {creatureItemId} in [creature capsule].");
        }

        return map.ToFrozenDictionary();
    }
}
