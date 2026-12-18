using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>
/// Reads <c>etc/imagecommunication.etc</c>: the gold charge and NPC entries gated by <c>[require quest]</c>.
/// </summary>
internal sealed class PvfImageCommunicationContentSource(PvfArchiveProvider provider)
    : IImageCommunicationContentSource, IContentWarmup
{
    private const string TablePath = "etc/imagecommunication.etc";

    private readonly Lazy<ImageCommunicationDefinition> definition =
        new(() => Read(provider), LazyThreadSafetyMode.ExecutionAndPublication);

    public string Name => "image-communication";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(definition.Value.Npcs.Count);

    public ImageCommunicationDefinition GetDefinition() => definition.Value;

    private static ImageCommunicationDefinition Read(PvfArchiveProvider provider) =>
        Parse(PvfDocument.TryOpen(provider.Archive, TablePath, PvfPreamble.Ignore)?.Sections
            ?? throw new InvalidDataException($"'{TablePath}' is missing from the archive."));

    internal static ImageCommunicationDefinition Parse(IReadOnlyList<PvfSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);

        int? chargeGold = null;
        var npcs = new List<ImageCommunicationNpcDefinition>();
        var seenNpcIndexes = new HashSet<int>();

        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            if (section.Name.Equals("[charge]", StringComparison.OrdinalIgnoreCase))
            {
                if (chargeGold is not null || section.Values.Count != 1)
                    throw new InvalidDataException($"'{TablePath}' declares an invalid [charge] section.");
                var value = Int(section.Values[0], "[charge]");
                if (value < 0)
                    throw new InvalidDataException($"'{TablePath}' declares a negative [charge] ({value}).");
                chargeGold = value;
                continue;
            }

            if (!section.Name.Equals("[npc]", StringComparison.OrdinalIgnoreCase))
                continue;

            var end = i + 1;
            while (end < sections.Count && !sections[end].Name.Equals("[/npc]", StringComparison.OrdinalIgnoreCase))
                end++;
            if (end == sections.Count)
                throw new InvalidDataException($"'{TablePath}' contains an unterminated [npc] block.");

            int? npcIndex = null;
            var requiredQuests = new List<int>();
            for (var inner = i + 1; inner < end; inner++)
            {
                var field = sections[inner];
                if (field.Name.Equals("[npc index]", StringComparison.OrdinalIgnoreCase))
                {
                    if (npcIndex is not null || field.Values.Count != 1)
                        throw new InvalidDataException($"'{TablePath}' contains an invalid [npc index].");
                    var id = Int(field.Values[0], "[npc index]");
                    if (id <= 0)
                        throw new InvalidDataException($"'{TablePath}' contains a non-positive [npc index] ({id}).");
                    npcIndex = id;
                }
                else if (field.Name.Equals("[require quest]", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var token in field.Values)
                    {
                        var questId = Int(token, "[require quest]");
                        if (questId <= 0)
                            throw new InvalidDataException($"'{TablePath}' contains a non-positive [require quest] ({questId}).");
                        requiredQuests.Add(questId);
                    }
                }
            }

            if (npcIndex is null)
                throw new InvalidDataException($"'{TablePath}' [npc] block is missing [npc index].");
            if (!seenNpcIndexes.Add(npcIndex.Value))
                throw new InvalidDataException($"'{TablePath}' declares duplicate [npc index] {npcIndex.Value}.");

            npcs.Add(new ImageCommunicationNpcDefinition(npcIndex.Value, requiredQuests));
            i = end;
        }

        if (chargeGold is null)
            throw new InvalidDataException($"'{TablePath}' is missing [charge].");
        if (npcs.Count == 0)
            throw new InvalidDataException($"'{TablePath}' declares no [npc] entries.");

        return new ImageCommunicationDefinition(chargeGold.Value, npcs);
    }

    private static int Int(PvfToken token, string tag) =>
        token.Kind == PvfTokenKind.Int32
            ? token.Value
            : throw new InvalidDataException($"'{TablePath}' {tag} requires an Int32 token.");
}
