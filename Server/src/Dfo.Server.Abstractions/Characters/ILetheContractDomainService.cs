using System.Collections.Immutable;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Characters;

/// <summary>
/// Owns the per-character PvE skill snapshot, repeated reset, and expiry restoration lifecycle of the Lethe Contract (premium type 33).
/// </summary>
public interface ILetheContractDomainService
{
    /// <summary>
    /// Captures pre-contract snapshots for unlocked PvE skill pages that do not already have one,
    /// without overwriting any existing snapshot (e.g. on renewal). Returns newly captured 0-based page indices.
    /// </summary>
    ValueTask<ImmutableArray<byte>> EnsureCapturedOnActivationAsync(
        AccountId accountId, CharacterId characterId, CancellationToken cancellationToken);

    /// <summary>
    /// Reconciles the character's Lethe contract state before the entry snapshot is read:
    /// restores expired snapshots if the contract is inactive, or captures unlocked PvE pages if active and unsaved.
    /// </summary>
    ValueTask ReconcileOnEntryAsync(
        AccountId accountId, ActiveCharacterState character, CancellationToken cancellationToken);

    ValueTask<bool> HasPendingNoticeAsync(CharacterId characterId, CancellationToken cancellationToken);

    /// <summary>Consumes the persisted post-entry NOTI 0x00B4 notice, if any, inside a write transaction.</summary>
    ValueTask<LetheContractNotice?> ConsumePendingNoticeAsync(
        CharacterId characterId, CancellationToken cancellationToken);

    ValueTask<bool> NeedsOnlineExpiryAsync(CharacterId characterId, CancellationToken cancellationToken);

    /// <summary>
    /// Executes CMD 0x00D2 (ONEDAY_LETHE) for the character's currently active unlocked PvE skill page.
    /// </summary>
    ValueTask<LetheContractResetResult> ResetActiveBuildAsync(
        SelectedSessionIdentity session, byte action, CancellationToken cancellationToken);

    /// <summary>
    /// Restores saved PvE skill snapshots when the Lethe contract expires while the character is online.
    /// </summary>
    ValueTask<LetheContractOnlineExpiryResult> RestoreExpiredOnlineAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken);
}
