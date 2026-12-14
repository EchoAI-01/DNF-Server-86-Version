using Dfo.Server.Application.Inventory;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Events;

internal static class NewYearGiftBoxRegistration
{
    private static readonly int[] PurchaseGroups = [70151, 70152, 70153];

    internal static IServiceCollection AddNewYearGiftBox(this IServiceCollection services)
    {
        services.AddManagedEvent<NewYearGiftBoxEvent>();
        services.AddCeraShopPurchaseGroupParticipant(nameof(NewYearGiftBoxEvent), PurchaseGroups,
            product =>
            {
                var admitted = product.EventTag == 100
                    && product.BuyOnlyCera
                    && product.GiftDisallowed
                    && product.Count == 1
                    && !product.IsService;
                return (admitted, admitted ? NewYearGiftBoxEvent.Definition.EventId : null);
            });
        return services;
    }
}
