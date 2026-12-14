using Dfo.Server.Application.PremiumContracts.Features;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.World;

internal sealed class CardFlipCostDomainService(IPremiumServiceDomainService premiums,
    IPremiumServiceUsageDomainService usage, IDomainTransactionAccessor transactions, TimeProvider clock) : ICardFlipCostDomainService
{
    public async ValueTask<CardFlipCostSettlement?> SettleAsync(AccountId accountId, CharacterId characterId,
        ClearRewardCardKind kind, int? basePrice, CancellationToken token, bool allowFreeGoldCard = true)
    {
        if (transactions.Current is null) throw new InvalidOperationException("Card cost settlement requires a transaction.");
        if (kind == ClearRewardCardKind.Paid && (basePrice is null || basePrice < 0)) return null;
        var price = kind == ClearRewardCardKind.Free ? 0 : basePrice!.Value;
        if (price > 0 && allowFreeGoldCard
            && await usage.TryUseAsync(new(accountId, characterId),
                FreeGoldCardContract.Use, token).ConfigureAwait(false))
            price = 0;
        var at = clock.GetUtcNow();
        return new(price, new(await premiums.For(accountId).ReadAtAsync(at, token).ConfigureAwait(false)),
            await usage.ReadAtAsync(characterId, at, token).ConfigureAwait(false)) { PremiumPreparedAt = at };
    }
}
