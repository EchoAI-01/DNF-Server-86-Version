using System.Collections.Immutable;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.PremiumContracts;
using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Protocol.Game.StateSynchronization;

// Store only values relevant to refresh. A rolling Black Diamond display term must not cause a send every tick.
internal sealed record PremiumRefreshState : SelectedSessionRefreshState
{
    private readonly DateTimeOffset period;
    private readonly ImmutableArray<AccountPremiumEntryState> active;

    internal PremiumRefreshState(DateTimeOffset period, PremiumSnapshotResult snapshot)
    {
        this.period = period;
        active = [.. snapshot.Entitlements.ActiveAt(snapshot.PreparedAt).OrderBy(x => x.PremiumType)
            .Select(x => x.PremiumType == (int)PremiumServiceType.BlackDiamond ? x with { ExpiresAtUnixSeconds = 0 } : x)];
    }

    public bool Equals(PremiumRefreshState? other) =>
        other is not null && period == other.period && active.SequenceEqual(other.active);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(period);
        foreach (var entry in active) hash.Add(entry);
        return hash.ToHashCode();
    }

    internal bool IsActive(PremiumServiceType type) => active.Any(x => x.PremiumType == (int)type);

    // A21 has explicit zero-duration notices only for these services, in this order.
    private static readonly ImmutableArray<PremiumServiceType> ClearOrder =
        [PremiumServiceType.CrystalContract, PremiumServiceType.GrowthContract, PremiumServiceType.LetheContract];

    internal IEnumerable<PremiumGrantedMessage> Expirations(PremiumRefreshState? previous,
        PremiumSnapshotResult snapshot, bool restored)
    {
        foreach (var type in ClearOrder)
        {
            if (IsActive(type)) continue;
            var wasHeld = previous?.IsActive(type) ?? snapshot.Entitlements.Premiums.Any(x => x.PremiumType == (int)type);
            if (wasHeld || (restored && type == PremiumServiceType.LetheContract))
                yield return new(new((int)type, 0), snapshot.PreparedAt);
        }
    }
}
