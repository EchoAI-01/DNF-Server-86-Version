using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Effects;

internal sealed class SetPurchaseRestrictionEffectHandler(ICharacterPurchaseRestrictionTable restrictions)
    : EffectHandler<SetPurchaseRestrictionEffect>
{
    public override ValueTask ValidateAsync(EffectExecutionContext c, SetPurchaseRestrictionEffect e, CancellationToken ct)
    {
        var nowUnix = c.At.ToUnixTimeSeconds();
        if (e.RestrictionId <= 0 || e.End <= nowUnix
            || e.End > CeraShopPurchaseRestrictionDomainService.PermanentEnd
            || e.Remaining is < 0 or > byte.MaxValue
            || (e.ExpectedEnd is null) != (e.ExpectedRemaining is null))
            throw new InvalidOperationException("Invalid purchase restriction effect.");
        if (e.ExpectedEnd is { } expectedEnd)
        {
            var expectedRemaining = e.ExpectedRemaining!.Value;
            if (expectedEnd <= 0 || expectedEnd > CeraShopPurchaseRestrictionDomainService.PermanentEnd
                || expectedRemaining is < 0 or > byte.MaxValue)
                throw new InvalidOperationException("Invalid purchase restriction expected state.");
            if ((expectedEnd == CeraShopPurchaseRestrictionDomainService.PermanentEnd || expectedEnd > nowUnix)
                && expectedRemaining <= e.Remaining)
                throw new InvalidOperationException("Active purchase restriction must strictly decrease remaining count.");
        }
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<EffectChange> ApplyAsync(EffectExecutionContext c, SetPurchaseRestrictionEffect e, CancellationToken ct)
    {
        c.Footprint.DemandEffects(c.Owner);
        if (!await restrictions.TrySetAsync(c.CharacterId, e.RestrictionId, e.ExpectedEnd, e.ExpectedRemaining, e.End, e.Remaining, ct).ConfigureAwait(false))
            throw new CeraShopPurchaseRejectedException(CeraShopRejection.StateChanged, "Purchase restriction changed before settlement.");
        return new PurchaseRestrictionChange(e.RestrictionId, e.End, e.Remaining);
    }
}
