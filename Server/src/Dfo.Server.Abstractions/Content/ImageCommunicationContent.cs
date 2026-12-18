namespace Dfo.Server.Abstractions.Content;

/// <summary>An NPC entry declared under <c>[npc]</c> in <c>etc/imagecommunication.etc</c>.</summary>
public sealed record ImageCommunicationNpcDefinition(int NpcIndex, IReadOnlyList<int> RequiredQuestIds);

/// <summary>Town video-call device configuration parsed from <c>etc/imagecommunication.etc</c>.</summary>
public sealed record ImageCommunicationDefinition(int ChargeGold, IReadOnlyList<ImageCommunicationNpcDefinition> Npcs);

/// <summary>Reads <c>etc/imagecommunication.etc</c> from the content archive.</summary>
public interface IImageCommunicationContentSource
{
    ImageCommunicationDefinition GetDefinition();
}
