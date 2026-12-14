using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Protocol.Game.StateSynchronization;

public sealed record PremiumSnapshotResult(AccountEntitlementEntryState Entitlements,
    IReadOnlyList<CharacterPremiumUsageSlotState> Usage, DateTimeOffset PreparedAt, bool IsCurrent = true);

internal static class PremiumSnapshotReader
{
    internal static async ValueTask<PremiumSnapshotResult> ReadAsync(ISelectedSessionDomainService sessions,
        IPremiumServiceDomainService premiums, IPremiumServiceUsageDomainService usage, TimeProvider clock,
        SelectedSessionIdentity session, CancellationToken token)
    {
        if (!sessions.IsInWorld(session))
            return new(new([]), [], clock.GetUtcNow(), false);
        return await ReadAtAsync(premiums, usage, session, clock.GetUtcNow(), token).ConfigureAwait(false);
    }

    internal static async ValueTask<PremiumSnapshotResult> ReadAtAsync(IPremiumServiceDomainService premiums,
        IPremiumServiceUsageDomainService usage, SelectedSessionIdentity session, DateTimeOffset at, CancellationToken token) =>
        new(new(await premiums.For(session.AccountId).ReadAtAsync(at, token).ConfigureAwait(false)),
            await usage.ReadAtAsync(session.CharacterId, at, token).ConfigureAwait(false), at);
}
