using System.Collections.Frozen;
using Dfo.Server.Data.Content;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Inventory;

/// <summary>
/// Feature-owned admission for CERA shop purchase groups. Each registered participant owns a disjoint set of
/// purchase group keys, validates whether a product declaring one of its groups is admitted for sale, and
/// optionally names the client event ID whose live open state must hold when settling the order.
/// </summary>
internal interface ICeraShopPurchaseGroupParticipant
{
    IReadOnlyCollection<int> PurchaseGroupIds { get; }

    bool AdmitsProduct(CeraShopProductDefinition product, out int? requiredClientEventId);
}

/// <summary>
/// Routes CERA shop purchase-group admission checks to their registered feature owners.
/// Every purchase group belongs to at most one registration; a duplicate registration fails at construction.
/// </summary>
internal sealed class CeraShopParticipants
{
    public static CeraShopParticipants Empty { get; } = new([]);

    private readonly FrozenDictionary<int, ICeraShopPurchaseGroupParticipant> byPurchaseGroup;

    public CeraShopParticipants(IEnumerable<ICeraShopPurchaseGroupParticipant> participants)
    {
        var index = new Dictionary<int, ICeraShopPurchaseGroupParticipant>();
        foreach (var participant in participants)
        {
            foreach (var groupId in participant.PurchaseGroupIds)
            {
                if (groupId <= 0)
                    throw new InvalidOperationException(
                        $"CERA shop purchase group {groupId} registered by {participant} must be positive.");
                if (!index.TryAdd(groupId, participant))
                    throw new InvalidOperationException(
                        $"CERA shop purchase group {groupId} is registered by both {index[groupId]} and {participant}.");
            }
        }
        byPurchaseGroup = index.ToFrozenDictionary();
    }

    public bool AdmitsPurchaseGroup(CeraShopProductDefinition product, out int? requiredClientEventId)
    {
        requiredClientEventId = null;
        return byPurchaseGroup.TryGetValue(product.PurchaseGroupId, out var participant)
            && participant.AdmitsProduct(product, out requiredClientEventId);
    }
}

internal static class CeraShopParticipantRegistration
{
    /// <summary>Registers feature-owned CERA shop purchase-group admission for the given group keys.</summary>
    internal static IServiceCollection AddCeraShopPurchaseGroupParticipant(this IServiceCollection services,
        string owner, int[] purchaseGroupIds,
        Func<CeraShopProductDefinition, (bool Admitted, int? RequiredClientEventId)> admits) =>
        services.AddSingleton<ICeraShopPurchaseGroupParticipant>(
            new DelegatedCeraShopPurchaseGroupParticipant(owner, purchaseGroupIds, admits));

    private sealed class DelegatedCeraShopPurchaseGroupParticipant(string owner, int[] purchaseGroupIds,
        Func<CeraShopProductDefinition, (bool Admitted, int? RequiredClientEventId)> admits)
        : ICeraShopPurchaseGroupParticipant
    {
        public IReadOnlyCollection<int> PurchaseGroupIds => purchaseGroupIds;

        public bool AdmitsProduct(CeraShopProductDefinition product, out int? requiredClientEventId)
        {
            var (admitted, required) = admits(product);
            requiredClientEventId = required;
            return admitted;
        }

        public override string ToString() => owner;
    }
}
