using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class StackableActionRuleService(IStackableActionDefinitionSource actions)
{
    public async ValueTask<StackableActionDefinition?> MatchAsync(int itemId, string expected, CancellationToken ct)
    {
        var definition = await actions.GetAsync(itemId, ct).ConfigureAwait(false);
        return definition is { IsReadable: true } && definition.Action == expected ? definition : null;
    }
}

internal sealed class AutoUseSpecialBuffPolicy(IItemUseRuleService rules) : IAutoUseSpecialBuffEligibility
{
    public async ValueTask<bool> AllowsAsync(int itemId, CancellationToken ct) =>
        itemId > 0 && await rules.RuleForAsync(itemId, ct).ConfigureAwait(false) is
            { StackableType: "[auto use special buff]", HasUnreadableDeclaration: false, EffectDurationMilliseconds: > 0 };
}
