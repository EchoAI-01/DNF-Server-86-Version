using Dfo.Server.Data.Auction;

namespace Dfo.Server.Abstractions.Auction;

/// <summary>Persists the single auction restock preset with an optimistic revision.</summary>
public interface IAuctionRestockConfigurationStore
{
    ValueTask AcquireWriteAsync(CancellationToken cancellationToken);
    ValueTask<AuctionRestockStoredDocument?> ReadAsync(CancellationToken cancellationToken);
    ValueTask<bool> SaveAsync(long expectedRevision, string input, DateTimeOffset at, string actor, CancellationToken cancellationToken);
}

/// <summary>How many templates the current PVF supplies to the preset.</summary>
public sealed record AuctionRestockCatalogSummary(
    int EquipmentTemplates,
    int MaterialTemplates,
    int ConsumableTemplates,
    int GoldTiers);

public sealed record AuctionRestockLiveSummary(
    int ActiveEquipmentRows,
    int ActiveStackableRows,
    int ActiveGoldRows,
    int ActiveBotSellers,
    int LargestSellerListingCount);

public sealed record AuctionRestockSettingsView(
    long Revision,
    AuctionRestockConfiguration Configuration,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy,
    AuctionRestockLiveSummary Summary,
    AuctionRestockCatalogSummary Catalog);

/// <summary>A request to remove active house-owned listings only; player listings are never touched.</summary>
public sealed record AuctionRestockDelistRequest(
    AuctionRestockCategory? Category,
    byte? Rarity,
    IReadOnlyList<int>? ItemIds);

public sealed record AuctionRestockActionResult(
    int Removed,
    int Inserted,
    int Equipment,
    int Material,
    int Consumable,
    int Gold);

/// <summary>The GM side of the auction restock preset and its immediate actions.</summary>
public interface IAuctionRestockAdministrationDomainService
{
    ValueTask<AuctionRestockSettingsView> ReadSettingsAsync(string gmSecret, CancellationToken cancellationToken);
    ValueTask<AuctionRestockSettingsView> ChangeSettingsAsync(string gmSecret, AuctionRestockConfiguration configuration,
        long expectedRevision, CancellationToken cancellationToken);
    ValueTask<AuctionRestockActionResult> RestockNowAsync(string gmSecret, CancellationToken cancellationToken);
    ValueTask<AuctionRestockActionResult> DelistAsync(string gmSecret, AuctionRestockDelistRequest request,
        CancellationToken cancellationToken);
}
