using System.Collections.Frozen;

namespace Dfo.Server.Data.Content;

/// <summary>PVF mappings from sealable creature item templates to their produced capsule item templates.</summary>
/// <remarks>
/// A21 ClientStatic (VA <c>0x01511ABF</c>, <c>0x01511ADC</c>, <c>0x0290FE60</c>):
/// <c>etc/chn_creaturecapsule.etc</c> serves normal seal tools (2683241 / 2683240), while
/// <c>etc/chn_creaturecapsuleforpackage.etc</c> serves the sacred/package seal tool (2683804).
/// </remarks>
public sealed record CreatureCapsuleTables(
    FrozenDictionary<int, int> NormalCapsules,
    FrozenDictionary<int, int> PackageCapsules);
