using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;

namespace Dfo.Server.Application.Effects;

internal sealed class GrantPotionBuffEffectHandler(IPotionBuffTable table) : EffectHandler<GrantPotionBuffEffect>
{
    public override ValueTask ValidateAsync(EffectExecutionContext context, GrantPotionBuffEffect effect, CancellationToken ct)
    {
        if (context.Session is null || effect.Duration <= TimeSpan.Zero || effect.BuffId <= 0)
            throw new InvalidOperationException("Invalid potion buff plan.");
        _ = context.At.Add(effect.Duration);
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<EffectChange> ApplyAsync(EffectExecutionContext context, GrantPotionBuffEffect effect, CancellationToken ct)
    {
        context.Footprint.DemandEffects(context.Owner);
        var previous = await table.ReadAsync(context.CharacterId, ct).ConfigureAwait(false);
        var row = new PotionBuffRow(effect.Kind, effect.ItemId, effect.BuffId,
            context.At.Add(effect.Duration));
        await table.ReplaceAsync(context.CharacterId, row, context.At, ct).ConfigureAwait(false);
        return new PotionBuffChange(context.Session!, row.BuffId,
            previous.Where(old => old.Kind == row.Kind || old.ExpiresAt <= context.At).Select(old => old.BuffId).ToArray(),
            [.. previous.Where(old => old.Kind != row.Kind && old.ExpiresAt > context.At), row]);
    }
}
