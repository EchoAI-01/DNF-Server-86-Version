using System.Collections.Immutable;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Application.PremiumContracts.Features;
using Dfo.Server.Abstractions.Channel;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Characters;

internal sealed class LetheContractDomainService(
    IPremiumServiceDomainService premiums,
    ICharacterTable characters,
    ICharacterSkillTable skills,
    ICharacterSkillBuildTable builds,
    ICharacterLetheSnapshotTable snapshots,
    ICharacterSkillStateDomainService skillState,
    ICharacterSkillPointDomainService skillPoints,
    ISelectedSessionDomainService sessions,
    IChannelEntryDomainService channels,
    IOnlineCharacterRuntimeDomainService onlineCharacters,
    IDomainTransactionAccessor transactions,
    TimeProvider clock) : ILetheContractDomainService
{
    public async ValueTask<ImmutableArray<byte>> EnsureCapturedOnActivationAsync(
        AccountId accountId, CharacterId characterId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (await characters.FindOwnerAsync(characterId, cancellationToken).ConfigureAwait(false) != accountId)
            throw new InvalidDataException("Lethe contract character owner is unavailable.");

        var currentBuilds = await builds.ReadAsync(characterId, cancellationToken).ConfigureAwait(false);
        var unlockedPages = currentBuilds.Builds.Where(build => build.IsUnlocked)
            .Select(build => build.Id.Value).OrderBy(page => page).ToArray();
        if (unlockedPages.Length == 0)
            return [];

        var allSkills = await skills.ReadEntryAsync(characterId, cancellationToken, SkillGroup.Pve)
            .ConfigureAwait(false);
        var capturedAt = clock.GetUtcNow().UtcTicks;
        var captured = ImmutableArray.CreateBuilder<byte>();

        foreach (var pageIndex in unlockedPages)
        {
            var pageRows = allSkills.Where(row => row.PageIndex == pageIndex)
                .Select(row => new CharacterLetheSnapshotSkillRow(
                    row.PageIndex, row.Slot, row.SkillId, row.Level, row.ExtraValues))
                .ToArray();
            if (await snapshots.TryInsertPageAsync(characterId, pageIndex, capturedAt, pageRows, cancellationToken)
                    .ConfigureAwait(false))
            {
                captured.Add(checked((byte)pageIndex));
            }
        }

        return captured.ToImmutable();
    }

    public async ValueTask ReconcileOnEntryAsync(
        AccountId accountId, ActiveCharacterState character, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var characterId = character.Identity.CharacterId;
        var active = await LetheContract.IsActiveAsync(premiums.For(accountId), cancellationToken)
            .ConfigureAwait(false);
        if (active)
        {
            var captured = await EnsureCapturedOnActivationAsync(accountId, characterId, cancellationToken)
                .ConfigureAwait(false);
            if (!captured.IsEmpty)
            {
                var currentBuilds = await builds.ReadAsync(characterId, cancellationToken).ConfigureAwait(false);
                var activePage = checked((byte)currentBuilds.Active.Value);
                var announcedPage = captured.Contains(activePage) ? activePage : captured[0];
                await snapshots.SavePendingNoticeAsync(
                    characterId,
                    new LetheContractNotice(LetheContractNoticeKind.SnapshotCaptured, announcedPage),
                    cancellationToken).ConfigureAwait(false);
            }
            return;
        }

        if (await RestoreSnapshotsCoreAsync(accountId, characterId, cancellationToken).ConfigureAwait(false))
        {
            await snapshots.SavePendingNoticeAsync(
                characterId,
                new LetheContractNotice(LetheContractNoticeKind.Expired),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask<bool> HasPendingNoticeAsync(CharacterId characterId, CancellationToken cancellationToken) =>
        await snapshots.FindPendingNoticeAsync(characterId, cancellationToken).ConfigureAwait(false) is not null;

    public async ValueTask<LetheContractNotice?> ConsumePendingNoticeAsync(
        CharacterId characterId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var notice = await snapshots.FindPendingNoticeAsync(characterId, cancellationToken).ConfigureAwait(false);
        if (notice is not null)
            await snapshots.DeletePendingNoticeAsync(characterId, cancellationToken).ConfigureAwait(false);
        return notice;
    }

    public async ValueTask<bool> NeedsOnlineExpiryAsync(CharacterId characterId, CancellationToken cancellationToken) =>
        await snapshots.HasAnyPageAsync(characterId, cancellationToken).ConfigureAwait(false)
        || (await snapshots.FindPendingNoticeAsync(characterId, cancellationToken).ConfigureAwait(false))?.Kind
           == LetheContractNoticeKind.Expired;

    public async ValueTask<LetheContractResetResult> ResetActiveBuildAsync(
        SelectedSessionIdentity session, byte action, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (action != 1)
            return new(LetheContractResetRejection.InvalidRequest);
        if (!sessions.IsInWorld(session))
            return new(LetheContractResetRejection.NoSession);

        var channel = await channels.ResolveAsync(session.ListenerPort, cancellationToken).ConfigureAwait(false);
        if (channel.CharacterSkillGroup != SkillGroup.Pve || onlineCharacters.StandingOf(session) is null)
            return new(LetheContractResetRejection.TownPveOnly);

        var now = clock.GetUtcNow();
        var active = await LetheContract.IsActiveAsync(premiums.For(session.AccountId), cancellationToken).ConfigureAwait(false);
        if (!active)
        {
            if (await RestoreSnapshotsCoreAsync(session.AccountId, session.CharacterId, cancellationToken)
                    .ConfigureAwait(false))
            {
                await snapshots.DeletePendingNoticeAsync(session.CharacterId, cancellationToken).ConfigureAwait(false);
                var restoredSkills = await ProjectPveSkillsAsync(session.CharacterId, cancellationToken)
                    .ConfigureAwait(false);
                return new(LetheContractResetRejection.NotContractUser, restoredSkills, [], ExpiredRestored: true, PreparedAt: now);
            }
            return new(LetheContractResetRejection.NotContractUser);
        }

        var currentBuilds = await builds.ReadAsync(session.CharacterId, cancellationToken).ConfigureAwait(false);
        var activeBuild = currentBuilds.Active;
        if (!currentBuilds.IsUnlocked(activeBuild))
            return new(LetheContractResetRejection.PageUnavailable);

        var captured = await EnsureCapturedOnActivationAsync(session.AccountId, session.CharacterId, cancellationToken)
            .ConfigureAwait(false);
        await skillState.ResetAsync(session.CharacterId, activeBuild, cancellationToken).ConfigureAwait(false);
        var projected = await ProjectPveSkillsAsync(session.CharacterId, cancellationToken).ConfigureAwait(false);
        return new(LetheContractResetRejection.None, projected, captured, ExpiredRestored: false, PreparedAt: now);
    }

    public async ValueTask<LetheContractOnlineExpiryResult> RestoreExpiredOnlineAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (!sessions.IsInWorld(session))
            return new(false);
        if (await LetheContract.IsActiveAsync(premiums.For(session.AccountId), cancellationToken)
                .ConfigureAwait(false))
            return new(false);

        // Recovery commits before the outbox accepts the frames. Keep the existing notice
        // until registration succeeds so a period change can retry projection without restoring twice.
        if (await RestoreSnapshotsCoreAsync(session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false))
            await snapshots.SavePendingNoticeAsync(session.CharacterId, new(LetheContractNoticeKind.Expired),
                cancellationToken).ConfigureAwait(false);
        else if ((await snapshots.FindPendingNoticeAsync(session.CharacterId, cancellationToken).ConfigureAwait(false))?.Kind
                 != LetheContractNoticeKind.Expired)
            return new(false);

        var channel = await channels.ResolveAsync(session.ListenerPort, cancellationToken).ConfigureAwait(false);
        var pveSkills = channel.CharacterSkillGroup == SkillGroup.Pve
            ? await ProjectPveSkillsAsync(session.CharacterId, cancellationToken).ConfigureAwait(false)
            : null;
        return new(true, pveSkills);
    }

    private async ValueTask<bool> RestoreSnapshotsCoreAsync(
        AccountId accountId, CharacterId characterId, CancellationToken cancellationToken)
    {
        var savedPages = await snapshots.ReadPagesAsync(characterId, cancellationToken).ConfigureAwait(false);
        if (savedPages.Count == 0)
            return false;

        if (await characters.FindOwnerAsync(characterId, cancellationToken).ConfigureAwait(false) != accountId)
            throw new InvalidDataException("Lethe contract restoration character owner is unavailable.");

        var current = await skills.ReadEntryAsync(characterId, cancellationToken, SkillGroup.Pve)
            .ConfigureAwait(false);
        foreach (var page in savedPages)
        {
            foreach (var row in current.Where(existing => existing.PageIndex == page.PageIndex))
            {
                if (await skills.RemoveAsync(characterId, row.PageIndex, row.Slot, cancellationToken, SkillGroup.Pve)
                        .ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Skill row changed during Lethe contract restoration.");
            }

            foreach (var saved in page.Skills)
            {
                await skills.InsertAsync(
                    characterId,
                    page.PageIndex,
                    saved.Slot,
                    saved.SkillId,
                    saved.Level,
                    cancellationToken,
                    SkillGroup.Pve,
                    saved.ExtraValues).ConfigureAwait(false);
            }
        }

        await snapshots.DeleteAllPagesAsync(characterId, cancellationToken).ConfigureAwait(false);
        await skillState.ReconcileLevelAsync(characterId, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async ValueTask<CharacterSkillsEntryState> ProjectPveSkillsAsync(
        CharacterId characterId, CancellationToken cancellationToken)
    {
        var facts = await skillState.ReadAsync(characterId, cancellationToken, SkillGroup.Pve).ConfigureAwait(false)
            ?? throw new InvalidDataException("Character PvE skills are unavailable.");
        var ledger = await skillPoints.LedgerAsync(characterId, cancellationToken, SkillGroup.Pve).ConfigureAwait(false)
            ?? throw new InvalidDataException("Character PvE skill ledger is unavailable.");
        return new CharacterSkillsEntryState(
            facts.Pages,
            [],
            facts.PointBasis,
            null,
            null,
            ledger.ToProtocolMirror());
    }

    private void RequireTransaction()
    {
        if (transactions.Current is null)
            throw new InvalidOperationException("Lethe contract mutation requires a domain transaction.");
    }
}
