using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Persistence;

public sealed record CharacterLetheSnapshotSkillRow(
    int PageIndex,
    int Slot,
    int SkillId,
    int Level,
    byte[] ExtraValues);

public sealed record CharacterLetheSnapshotPageRow(
    int PageIndex,
    long CapturedAtUtcTicks,
    IReadOnlyList<CharacterLetheSnapshotSkillRow> Skills);

/// <summary>
/// Persists pre-contract PvE skill snapshots and pending login notices for the Lethe Contract (premium type 33).
/// </summary>
public interface ICharacterLetheSnapshotTable
{
    ValueTask<IReadOnlyList<CharacterLetheSnapshotPageRow>> ReadPagesAsync(
        CharacterId characterId, CancellationToken cancellationToken);

    ValueTask<bool> HasAnyPageAsync(CharacterId characterId, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts a snapshot page and its skill rows if no snapshot exists yet for <paramref name="pageIndex"/>.
    /// Returns true if inserted, false if the page already had a snapshot.
    /// </summary>
    ValueTask<bool> TryInsertPageAsync(
        CharacterId characterId,
        int pageIndex,
        long capturedAtUtcTicks,
        IReadOnlyList<CharacterLetheSnapshotSkillRow> skills,
        CancellationToken cancellationToken);

    ValueTask DeleteAllPagesAsync(CharacterId characterId, CancellationToken cancellationToken);

    ValueTask<LetheContractNotice?> FindPendingNoticeAsync(
        CharacterId characterId, CancellationToken cancellationToken);

    ValueTask SavePendingNoticeAsync(
        CharacterId characterId, LetheContractNotice notice, CancellationToken cancellationToken);

    ValueTask DeletePendingNoticeAsync(CharacterId characterId, CancellationToken cancellationToken);
}
