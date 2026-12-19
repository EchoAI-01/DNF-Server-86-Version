using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class EquipmentEnchantRuleService(IEquipmentEnchantContentSource content) : IEquipmentEnchantRuleService
{
    public async ValueTask<EquipmentEnchantDecision?> ResolveAsync(ItemSnapshot bead, int equipmentItemId, Func<int, int> draw, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draw);
        var expert = await content.ResolveExpertBeadAsync(bead.ItemId, bead.EnchantUpgradeCount, equipmentItemId, ct)
            .ConfigureAwait(false);
        if (Matches(expert, bead.ItemId)) return new(expert!.CardItemId, bead.EnchantUpgradeCount);

        if (bead.EnchantUpgradeCount != 0) return null;
        var ordinary = await content.ResolveAsync(bead.ItemId, equipmentItemId, ct).ConfigureAwait(false);
        if (!Matches(ordinary, bead.ItemId)) return null;
        var candidates = ordinary!.CandidateCardItemIds;
        if (candidates.Count == 0 || candidates.Any(id => id <= 0)) return null;
        if (candidates.Count == 1) return new(candidates[0], null);
        var index = draw(candidates.Count);
        if ((uint)index >= (uint)candidates.Count)
            throw new ArgumentOutOfRangeException(nameof(draw), index, "Enchant roll index is outside the candidate pool.");
        return new(candidates[index], null);
    }

    public ValueTask<bool> AcceptsExpertCardAsync(ItemSnapshot card, int equipmentItemId, CancellationToken ct) =>
        content.ValidateExpertCardAsync(card.ItemId, card.EnchantUpgradeCount, equipmentItemId, ct);

    public async ValueTask<bool> CanProduceExpertBeadAsync(ItemSnapshot card, int beadItemId, CancellationToken ct) =>
        await content.ValidateExpertCardAsync(card.ItemId, card.EnchantUpgradeCount, null, ct).ConfigureAwait(false)
        && await content.ResolveExpertBeadAsync(beadItemId, card.EnchantUpgradeCount, null, ct).ConfigureAwait(false) is not null;

    private static bool Matches(EquipmentEnchantDefinition? definition, int beadItemId) =>
        definition is { CardItemId: > 0 } && definition.BeadItemId == beadItemId;
}
