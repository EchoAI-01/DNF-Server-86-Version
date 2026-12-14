using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Effects;

internal sealed class RecordCeraPurchaseGroupEffectHandler(IAccountCeraPurchaseGroupTable groups)
    : EffectHandler<RecordCeraPurchaseGroupEffect>
{
    public override ValueTask ValidateAsync(EffectExecutionContext c, RecordCeraPurchaseGroupEffect e, CancellationToken ct)
    {
        if (e.GroupId <= 0)
            throw new InvalidOperationException("Invalid CERA purchase group effect.");
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<EffectChange> ApplyAsync(EffectExecutionContext c, RecordCeraPurchaseGroupEffect e, CancellationToken ct)
    {
        c.Footprint.DemandEffects(c.Owner);
        if (!await groups.TryRecordAsync(c.AccountId, e.GroupId, c.At.ToUnixTimeSeconds(), ct).ConfigureAwait(false))
            throw new CeraShopPurchaseRejectedException(CeraShopRejection.StateChanged, $"Purchase group {e.GroupId} was already purchased by this account.");
        return new CeraPurchaseGroupChange(e.GroupId);
    }
}
