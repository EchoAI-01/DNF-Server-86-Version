using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Pvp;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Benefits;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Pvp;

internal sealed class StreetAssaultProtectionDomainService(
    GameplayBenefitsQuery<SelectedSessionIdentity> benefits, OnlineCharacterRuntimeDomainService online,
    IDomainTransactionAccessor transactions, IPartyService parties) : IStreetAssaultProtectionDomainService
{
    private sealed record RecentChallenge : IGameplayBenefitEffect;
    private static readonly SessionGrant Challenge = new(
        new("street-assault-challenge", "Recent street challenge", 0, new RecentChallenge()),
        BenefitStacking.Refresh, TimeSpan.FromMinutes(10));

    // Street invitations currently admit solo players only. Check both participants again at acceptance.
    public async ValueTask<bool> IsProtectedAsync(SelectedSessionIdentity session, CancellationToken ct) =>
        (await benefits.ReadAsync(session, ct, GameplayBenefitScope.For(session.CharacterId)).ConfigureAwait(false))
            .Effects<StreetAssaultImmunity>().Any();

    public void RecordChallenge(SelectedSessionIdentity session)
    {
        var tx = transactions.Current ?? throw new InvalidOperationException("Challenge requires a transaction.");
        if (online.BenefitsOf(session)?.Grant(Challenge, tx) != true)
            throw new InvalidOperationException("Challenge requires the current character session.");
    }

    public ItemUsability CanUsePeaceShout(SelectedSessionIdentity session)
    {
        var current = online.BenefitsOf(session);
        if (current is null) return ItemUsability.CharacterStateUnavailable;
        if (current.Read(transactions.Current).Effects<RecentChallenge>().Any())
            return ItemUsability.RecentStreetChallenge;
        var key = parties.KeyOf(session.CharacterId);
        if (key.Kind == PartyKeyKind.Real && parties.FindByKey(key) is { } party
            && party.Members.Any(member => member.CharacterId != session.CharacterId
                && online.BenefitsOf(member.CharacterId)?.Read(transactions.Current).Effects<RecentChallenge>().Any() == true))
            return ItemUsability.PartyStreetChallenge;
        return ItemUsability.Allowed;
    }
}
