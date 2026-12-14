using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class InventoryExpansionRuleService(IInventoryExpansionDefinitionSource content,
    IStackableActionDefinitionSource actions) : IInventoryExpansionRuleService
{
    public ValueTask<AccountCargoDefinition> AccountCargoAsync(CancellationToken ct) => content.AccountCargoAsync(ct);
    public async ValueTask<InventoryExpansionGrant?> ItemAsync(int itemId, int current, CancellationToken ct)
    {
        var fixedGrant = await content.ItemAsync(itemId, ct).ConfigureAwait(false);
        if (fixedGrant is not null) return fixedGrant;

        // Only reviewed one-stage tickets. The older 490001778 names a 152-slot cap.
        var expected = itemId switch
        {
            10005198 or 10005815 or 10006262 or 490000403 or 10007903 or 10008055 or 10008120
                or 490003336 or 490700005 or 490001465 or 490001658 or 490001934 or 490002122 or 490003351
                => "[upgrade cargo]",
            490001777 or 490003335 or 490002123 or 490001976 or 490002829 or 490003088 or 490003555
                => "[upgrade inventory]",
            490001901 or 490002007 => "[upgrade account cargo]",
            _ => null,
        };
        if (expected is null) return null;
        var action = await actions.GetAsync(itemId, ct).ConfigureAwait(false);
        if (action is not { IsReadable: true, ActionOperands: [], MinimumLevel: <= 1, MaximumLevel: >= 86,
                ExpiresAtUnixSeconds: 0 } || action.Action != expected)
            return null;
        if (expected == "[upgrade account cargo]")
        {
            if (current == 0) return null;
            var next = NextTier(await AccountCargoAsync(ct).ConfigureAwait(false), current);
            return next is null ? null : new(InventoryExpansionKind.AccountCargo, next.Capacity);
        }
        return expected == "[upgrade inventory]"
            ? new(InventoryExpansionKind.Main, current + 8)
            : new(InventoryExpansionKind.PersonalCargo, Math.Max(8, current) + 16);
    }

    public AccountCargoTier? NextTier(AccountCargoDefinition definition, int current) => Next(definition, current);
    public bool CanUpgrade(InventoryExpansionGrant grant, int current, AccountCargoDefinition account, bool purchase) => grant.Kind switch
    {
        InventoryExpansionKind.PersonalCargo => (current == 0 || current is >= 8 and <= 200 && (current - 8) % 16 == 0)
            && grant.Parameter is >= 24 and <= 200 && (grant.Parameter - 8) % 16 == 0
            && (purchase ? grant.Parameter == Math.Max(current, 8) + 16 : grant.Parameter > Math.Max(current, 8)),
        InventoryExpansionKind.Main => current is 0 or 8 or 16 && grant.Parameter == current + 8 && grant.Parameter <= 24,
        InventoryExpansionKind.Avatar => current is >= 0 and < 105 && current % 7 == 0 && grant.Parameter == current + 7,
        InventoryExpansionKind.AccountCargo => Next(account, current) is { } next && next.Capacity == grant.Parameter
            && (!purchase || next.ProductId > 0 && next.ProductId == grant.ProductId),
        _ => false,
    };
    internal static AccountCargoTier? Next(AccountCargoDefinition definition, int current)
    {
        if (current == 0) return definition.Tiers.FirstOrDefault();
        for (var i = 0; i + 1 < definition.Tiers.Count; i++)
            if (definition.Tiers[i].Capacity == current) return definition.Tiers[i + 1];
        return null;
    }
}
