using Dfo.Server.Abstractions.Administration;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Initialization;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.Auction;

namespace Dfo.Server.Application.Auction;

internal sealed class AuctionRestockAdministrationDomainService(
    IGmAccessDomainService access,
    IAuctionRestockConfigurationStore store,
    IAuctionRestockConfigurationDomainService configuration,
    IAuctionRestockDomainService restock,
    IAuctionRestockRuleService rules,
    IAuctionDomainStore auctionStore,
    AuctionHouseStockDomainService stock,
    IGmAuditDomainService audit,
    TimeProvider clock) : IAuctionRestockAdministrationDomainService
{
    public async ValueTask<AuctionRestockSettingsView> ReadSettingsAsync(string gmSecret, CancellationToken cancellationToken)
    {
        await AuthorizeAsync(gmSecret, cancellationToken).ConfigureAwait(false);
        var snapshot = await configuration.ReadAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var live = await auctionStore.ReadRestockSummaryAsync(now, cancellationToken).ConfigureAwait(false);
        var catalog = await rules.CatalogAsync(cancellationToken).ConfigureAwait(false);
        return View(snapshot, live, catalog);
    }

    public async ValueTask<AuctionRestockSettingsView> ChangeSettingsAsync(string gmSecret,
        AuctionRestockConfiguration settings, long expectedRevision, CancellationToken cancellationToken)
    {
        await store.AcquireWriteAsync(cancellationToken).ConfigureAwait(false);
        var actor = await AuthorizeAsync(gmSecret, cancellationToken).ConfigureAwait(false);
        var saved = await configuration.SaveAsync(settings, expectedRevision, actor.LoginName, cancellationToken).ConfigureAwait(false);
        var live = await auctionStore.ReadRestockSummaryAsync(clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var catalog = await rules.CatalogAsync(cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(new(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), "ChangeAuctionRestock", actor.Id,
            actor.LoginName, "拍卖行上架预设", "Succeeded",
            $"版本 {saved.Revision}；自动补货 {Switch(saved.Configuration.Enabled)}；装备 {Switch(saved.Configuration.Equipment.Enabled)}，材料 {Switch(saved.Configuration.Material.Enabled)}，消耗品 {Switch(saved.Configuration.Consumable.Enabled)}，金币寄售 {Switch(saved.Configuration.Gold.Enabled)}；单物品规则 {saved.Configuration.ItemRules.Count} 条；稀有度规则 {saved.Configuration.RarityRules.Count} 条；价格规则 {saved.Configuration.PriceRules.Count} 条"),
            cancellationToken).ConfigureAwait(false);
        return View(saved, live, catalog);
    }

    public async ValueTask<AuctionRestockActionResult> RestockNowAsync(string gmSecret, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(gmSecret, cancellationToken).ConfigureAwait(false);
        var result = await restock.RestockAsync(true, cancellationToken).ConfigureAwait(false);
        await audit.AppendAsync(new(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), "RestockAuction", actor.Id,
            actor.LoginName, "拍卖行即时补货", "Succeeded",
            $"新增 {result.Inserted} 条（装备 {result.Equipment}、材料 {result.Material}、消耗品 {result.Consumable}、金币 {result.Gold}），清理 {result.Removed} 条"),
            cancellationToken).ConfigureAwait(false);
        return new(result.Removed, result.Inserted, result.Equipment, result.Material, result.Consumable, result.Gold);
    }

    public async ValueTask<AuctionRestockActionResult> DelistAsync(string gmSecret, AuctionRestockDelistRequest request,
        CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(gmSecret, cancellationToken).ConfigureAwait(false);
        if (request is null) throw new ArgumentException("下架请求缺失。");
        if (request.Category is { } requestedCategory && !Enum.IsDefined(requestedCategory))
            throw new ArgumentException("下架的物品分类无效。");
        if (request.Rarity is { } rarity && rarity > 6) throw new ArgumentException("稀有度必须在 0–6。");
        if (request.Category == AuctionRestockCategory.Gold && request.Rarity is not null)
            throw new ArgumentException("金币寄售下架不能按稀有度筛选。");
        if (request.ItemIds is { Count: > 500 }) throw new ArgumentException("单次最多指定 500 个物品。");
        if (request.ItemIds?.Any(id => id <= 0) == true) throw new ArgumentException("物品 ID 必须为正整数。");
        if (request.Category == AuctionRestockCategory.Gold && request.ItemIds is { Count: > 0 })
            throw new ArgumentException("金币寄售下架不能同时指定物品 ID。");

        var market = request.Category switch
        {
            AuctionRestockCategory.Gold => AuctionMarket.GoldConsignment,
            AuctionRestockCategory.Equipment or AuctionRestockCategory.Material or AuctionRestockCategory.Consumable => AuctionMarket.Items,
            _ => (AuctionMarket?)null,
        };
        IReadOnlyList<int>? itemIds = request.ItemIds is { Count: > 0 } ? request.ItemIds.Distinct().ToArray() : null;
        if (itemIds is null && (request.Category is AuctionRestockCategory.Equipment
                or AuctionRestockCategory.Material or AuctionRestockCategory.Consumable || request.Rarity is not null))
        {
            var catalog = await rules.CatalogAsync(cancellationToken).ConfigureAwait(false);
            itemIds = request.Category switch
            {
                AuctionRestockCategory.Equipment => catalog.Equipment
                    .Where(item => request.Rarity is null || item.Rarity == request.Rarity)
                    .Select(item => item.ItemId).ToArray(),
                AuctionRestockCategory.Material => catalog.Stackables
                    .Where(item => item.IsMaterial && (request.Rarity is null || item.Rarity == request.Rarity))
                    .Select(item => item.ItemId).ToArray(),
                AuctionRestockCategory.Consumable => catalog.Stackables
                    .Where(item => !item.IsMaterial && (request.Rarity is null || item.Rarity == request.Rarity))
                    .Select(item => item.ItemId).ToArray(),
                null when request.Rarity is { } rarityFilter => catalog.Equipment.Where(item => item.Rarity == rarityFilter)
                    .Select(item => item.ItemId)
                    .Concat(catalog.Stackables.Where(item => item.Rarity == rarityFilter).Select(item => item.ItemId))
                    .ToArray(),
                _ => null,
            };
            if (request.Category is AuctionRestockCategory.Equipment or AuctionRestockCategory.Material or AuctionRestockCategory.Consumable
                && itemIds is { Count: 0 })
                return new(0, 0, 0, 0, 0, 0);
        }

        var listed = await auctionStore.ActiveBotListingsAsync(itemIds, market, cancellationToken).ConfigureAwait(false);
        foreach (var listing in listed)
            await stock.DestroyAsync(listing, cancellationToken).ConfigureAwait(false);
        var removed = await auctionStore.DeleteBotListingsAsync(listed.Select(listing => listing.Id).ToArray(), cancellationToken)
            .ConfigureAwait(false);
        var target = request.Category switch
        {
            AuctionRestockCategory.Equipment => "装备",
            AuctionRestockCategory.Material => "材料",
            AuctionRestockCategory.Consumable => "消耗品",
            AuctionRestockCategory.Gold => "金币寄售",
            _ when request.Rarity is { } rarityFilter => $"稀有度 {rarityFilter}",
            _ => "全部",
        };
        await audit.AppendAsync(new(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), "DelistAuction", actor.Id,
            actor.LoginName, "拍卖行即时下架", "Succeeded",
            $"{target}；下架 {removed} 条" + (itemIds is { Count: > 0 } ? $"；指定物品 {itemIds.Count} 个" : string.Empty)),
            cancellationToken).ConfigureAwait(false);
        return new(removed, 0, 0, 0, 0, 0);
    }

    private async ValueTask<GmIdentity> AuthorizeAsync(string secret, CancellationToken cancellationToken)
    {
        var actor = await access.IdentifyAsync(secret, cancellationToken).ConfigureAwait(false)
            ?? throw new GmMailException(GmMailRefusal.Unauthorized, "会话已失效。");
        if (!actor.Permissions.HasFlag(GmPermission.All))
            throw new GmMailException(GmMailRefusal.Forbidden, "仅全权限管理员可管理拍卖行上架配置。");
        return actor;
    }

    private static AuctionRestockSettingsView View(AuctionRestockConfigurationSnapshot snapshot,
        AuctionRestockLiveSummary live, AuctionRestockCatalog catalog) =>
        new(snapshot.Revision, snapshot.Configuration, snapshot.UpdatedAt, snapshot.UpdatedBy,
            live,
            new(catalog.Equipment.Count, catalog.Stackables.Count(item => item.IsMaterial),
                catalog.Stackables.Count(item => !item.IsMaterial), catalog.Gold.Count));

    private static string Switch(bool value) => value ? "开" : "关";
}
