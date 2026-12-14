using System.Collections.Immutable;

namespace Dfo.Server.Data.Characters;

/// <summary>Domain outcome queued for post-entry delivery after Lethe contract reconciliation.</summary>
public enum LetheContractNoticeKind : byte
{
    /// <summary>The contract expired while offline and the pre-contract PvE builds were restored.</summary>
    Expired = 1,

    /// <summary>Initial pre-contract PvE skill snapshots were captured for the character.</summary>
    SnapshotCaptured = 2,
}

/// <summary>Persisted domain notice; <see cref="PageIndex"/> is zero-based when <see cref="Kind"/> is <see cref="LetheContractNoticeKind.SnapshotCaptured"/>.</summary>
public sealed record LetheContractNotice(LetheContractNoticeKind Kind, byte? PageIndex = null);

public enum LetheContractResetRejection
{
    None,
    NoSession,
    InvalidRequest,
    TownPveOnly,
    NotContractUser,
    PageUnavailable,
}

public sealed record LetheContractResetResult(
    LetheContractResetRejection Rejection,
    CharacterSkillsEntryState? Skills = null,
    ImmutableArray<byte> CapturedPages = default,
    bool ExpiredRestored = false,
    DateTimeOffset PreparedAt = default);

public sealed record LetheContractOnlineExpiryResult(
    bool Restored,
    CharacterSkillsEntryState? PveSkills = null);
