using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Abstractions.Auction;

/// <summary>
/// The reserved seller band for house-owned restock listings.
/// </summary>
/// <remarks>
/// The band is deliberately outside the identity range created by accounts. A bot seller has no
/// account or character row, cannot log in, and is never the recipient of seller proceeds; the
/// auction domain treats any listing in this range as an anonymous house offer.
/// </remarks>
public static class AuctionBotSellers
{
    public const int FirstCharacterId = 99_000_001;
    public const int LastCharacterId = 99_999_999;
    public const int MaximumActiveListings = 10;

    public static bool IsBot(CharacterId seller) => IsBotId(seller.Value);

    public static bool IsBotId(int seller) =>
        seller is >= FirstCharacterId and <= LastCharacterId;
}

public enum AuctionRestockItemCategory : byte
{
    Equipment,
    Material,
    Consumable,
}

/// <summary>
/// One PVF template the auction house may stock, with its content facts only.
/// </summary>
/// <remarks>
/// <paramref name="Facets"/> carries the same job/weapon/material/slot facets the client's
/// category tree filters on, so the restock can spread its shelf along the axes a shopper browses.
/// </remarks>
public sealed record AuctionRestockItemTemplate(
    int ItemId,
    string Name,
    AuctionRestockItemCategory Category,
    byte ItemKind,
    ItemTraits Traits,
    ItemWorldClass WorldClass,
    AuctionItemFamily Family,
    byte Rarity,
    byte MinimumLevel,
    string? EquipmentType,
    string? StackableType,
    ushort Durability,
    int StackLimit,
    bool MagicSealed,
    int BasePrice,
    bool Packagable,
    bool Timed,
    int CashPrice,
    MailItemAttachType AttachType,
    int? TradeLimitMax,
    AuctionItemCategory Facets = default);

/// <summary>Content facts for the auction house's house-owned restock catalog.</summary>
public interface IAuctionRestockItemSource
{
    ValueTask<IReadOnlyList<AuctionRestockItemTemplate>> GetCandidatesAsync(CancellationToken cancellationToken);
}

/// <summary>One gold consignment tier and the gold it represents.</summary>
public sealed record AuctionConsignmentTier(int ItemId, int Gold);
