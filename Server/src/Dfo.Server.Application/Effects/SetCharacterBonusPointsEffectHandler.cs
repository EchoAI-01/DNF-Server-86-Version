using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Effects;

internal sealed class SetCharacterBonusPointsEffectHandler(ICharacterEntryTable entries, ICharacterTable characters)
    : EffectHandler<SetCharacterBonusPointsEffect>
{
    public override ValueTask ValidateAsync(EffectExecutionContext context,
        SetCharacterBonusPointsEffect effect, CancellationToken ct)
    {
        if (effect.Expected.BonusSp < 0 || effect.Expected.BonusTp < 0
            || effect.Value.BonusSp < effect.Expected.BonusSp
            || effect.Value.BonusTp < effect.Expected.BonusTp)
            throw new ArgumentException("Invalid bonus skill point target.");
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<EffectChange> ApplyAsync(EffectExecutionContext context,
        SetCharacterBonusPointsEffect effect, CancellationToken ct)
    {
        context.Footprint.DemandEffects(context.Owner);
        var current = await entries.FindBonusPointsAsync(context.CharacterId, ct).ConfigureAwait(false);
        context.Footprint.DemandEffects(context.Owner);
        if (current is null || current.BonusSp != effect.Expected.BonusSp
            || current.BonusTp != effect.Expected.BonusTp)
            throw new InvalidOperationException("Decided bonus skill point target changed.");
        if (await characters.SetBonusPointsAsync(context.CharacterId, effect.Expected.BonusSp,
            effect.Expected.BonusTp, effect.Value.BonusSp, effect.Value.BonusTp, ct).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Bonus skill point target refused the write.");
        return new CharacterBonusPointsChange(effect.Value);
    }
}
