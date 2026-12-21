using Dfo.Server.Data.Content;

namespace Dfo.Server.Abstractions.Content;

public interface ICeraShopDefinitionSource
{
    int AvatarGiftType(int itemId);
    ValueTask<CeraShopProductDefinition?> GetProductAsync(int productId, CancellationToken cancellationToken);
    ValueTask<CeraShopItemDefinition?> GetItemAsync(int itemId, CancellationToken cancellationToken);

    /// <summary>Every item the cash shop sells; the self-service portal gates these behind its own mall switch.</summary>
    ValueTask<IReadOnlySet<int>> ItemIdsAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlySet<int>>(new HashSet<int>());
}
