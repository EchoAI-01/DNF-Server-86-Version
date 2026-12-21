using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Application.Auction;
using Dfo.Server.Data.Auction;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Host.Tests;

/// <summary>The GM auction page: preset round-trip, strict validation, immediate actions and their audit.</summary>
public sealed class GmAuctionHttpTests
{
    private const string SettingsPath = "/api/gm/v1/auction/settings";
    private const string RestockPath = "/api/gm/v1/auction/restock";
    private const string DelistPath = "/api/gm/v1/auction/delist";

    [Fact]
    public async Task Preset_round_trips_with_revision_validation_and_full_permission()
    {
        Action<IServiceCollection> register = FakeRules.Register;
        await using (var denied = await GmTestHost.StartAsync(permissions: "QueryPlayers,SendMail,GrantCera",
            configureServices: register))
        {
            var deniedCsrf = await GmCeraHttpTests.Login(denied);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.Client.GetAsync(SettingsPath)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsync(SettingsPath, deniedCsrf, new { configuration = AuctionRestockConfiguration.Default, revision = 0 })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsync(RestockPath, deniedCsrf)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsync(DelistPath, deniedCsrf, new { category = "Equipment" })).StatusCode);
        }

        await using var host = await GmTestHost.StartAsync(configureServices: register);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(SettingsPath)).StatusCode);
        var csrf = await GmCeraHttpTests.Login(host);
        var initial = await JsonAsync(await host.Client.GetAsync(SettingsPath));
        Assert.Equal(0, initial.GetProperty("revision").GetInt64());
        Assert.False(initial.GetProperty("configuration").GetProperty("enabled").GetBoolean());
        Assert.Equal(1, initial.GetProperty("catalog").GetProperty("equipmentTemplates").GetInt32());

        var settings = AuctionRestockConfiguration.Default with { Enabled = true, MaxListingsPerSeller = 20 };
        using (var saved = await host.PostAsync(SettingsPath, csrf, new { configuration = settings, revision = 0 }))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var body = await JsonAsync(saved);
            Assert.Equal(1, body.GetProperty("revision").GetInt64());
            Assert.True(body.GetProperty("configuration").GetProperty("enabled").GetBoolean());
            Assert.Equal(20, body.GetProperty("configuration").GetProperty("maxListingsPerSeller").GetInt32());
        }
        using (var stale = await host.PostAsync(SettingsPath, csrf, new { configuration = settings, revision = 0 }))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }
        using (var invalid = await host.PostAsync(SettingsPath, csrf, new { configuration = settings with { MaxInsertPerRun = -1 }, revision = 1 }))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var missing = await host.PostAsync(SettingsPath, csrf, new { revision = 1 }))
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var extra = new HttpRequestMessage(HttpMethod.Post, SettingsPath)
        {
            Content = new StringContent("{\"configuration\":null,\"revision\":1,\"extra\":true}", Encoding.UTF8, "application/json"),
        };
        extra.Headers.Add("X-GM-CSRF", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.SendAsync(extra)).StatusCode);
        Assert.Equal(["1"], await host.ReadAsync("SELECT revision FROM auction_restock_settings;"));
        Assert.NotEmpty(await host.ReadAsync("SELECT input FROM auction_restock_settings WHERE input LIKE '%\"enabled\":true%'"));
    }

    [Fact]
    public async Task Malformed_stored_json_falls_back_and_keeps_the_revision_so_it_can_be_overwritten()
    {
        await using var host = await GmTestHost.StartAsync(configureServices: FakeRules.Register);
        var csrf = await GmCeraHttpTests.Login(host);
        await host.ExecuteAsync("INSERT INTO auction_restock_settings(id,revision,input,updated_at,updated_by) VALUES(1,7,'not-json',0,'broken');");
        var read = await JsonAsync(await host.Client.GetAsync(SettingsPath));
        Assert.Equal(7, read.GetProperty("revision").GetInt64());
        Assert.False(read.GetProperty("configuration").GetProperty("enabled").GetBoolean());
        using (var saved = await host.PostAsync(SettingsPath, csrf, new { configuration = AuctionRestockConfiguration.Default with { Enabled = true }, revision = 7 }))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.Equal(8, (await JsonAsync(saved)).GetProperty("revision").GetInt64());
        }
        Assert.Equal(["8"], await host.ReadAsync("SELECT revision FROM auction_restock_settings;"));
    }

    [Fact]
    public async Task Immediate_restock_and_delist_only_touch_house_listings_and_are_audited()
    {
        var auctionStore = new FakeAuctionStore();
        await using var host = await GmTestHost.StartAsync(configureServices: services =>
        {
            FakeRules.Register(services);
            services.AddSingleton<IAuctionDomainStore>(auctionStore);
        },
            configuration: new Dictionary<string, string?> { ["Auction:Restock:Enabled"] = "false" });
        var csrf = await GmCeraHttpTests.Login(host);
        using (var restock = await host.PostAsync(RestockPath, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, restock.StatusCode);
            var result = await JsonAsync(restock);
            Assert.Equal(1, result.GetProperty("inserted").GetInt32());
            Assert.Equal(1, result.GetProperty("equipment").GetInt32());
        }
        Assert.Equal(1, auctionStore.Active);

        var settings = await JsonAsync(await host.Client.GetAsync(SettingsPath));
        Assert.Equal(1, settings.GetProperty("summary").GetProperty("activeEquipmentRows").GetInt32());
        using (var delist = await host.PostAsync(DelistPath, csrf, new { category = "Equipment" }))
        {
            Assert.Equal(HttpStatusCode.OK, delist.StatusCode);
            Assert.Equal(1, (await JsonAsync(delist)).GetProperty("removed").GetInt32());
        }
        Assert.Equal(0, auctionStore.Active);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostAsync(DelistPath, csrf, new { category = "Gold", rarity = 3 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostAsync(DelistPath, csrf, new { category = "Bogus" })).StatusCode);

        var actions = string.Join(',', await host.ReadAsync("SELECT action FROM gm_audit ORDER BY occurred_at, operation_id"));
        Assert.Contains("RestockAuction", actions);
        Assert.Contains("DelistAuction", actions);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private sealed class FakeRules : IAuctionRestockRuleService
    {
        private static readonly AuctionRestockEquipmentItem Equipment = new(27312, "测试武器", 2, 80, 1000, "weapon",
            AuctionItemFamily.Weapon, true, false,
            new AuctionItemCategory(AuctionJobGroup.Swordman, AuctionWeaponKind.Greatsword, AuctionArmorMaterial.None,
                AuctionEquipmentSlot.Weapon));

        internal static void Register(IServiceCollection services)
        {
            services.AddSingleton<IAuctionRestockRuleService>(new FakeRules());
        }

        public ValueTask<AuctionRestockCatalog> CatalogAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AuctionRestockCatalog([Equipment], [], [new(2681725, 1_000_000)]));

        public ValueTask<AuctionRestockPlan> PlanAsync(DateTimeOffset now, AuctionRestockConfiguration configuration,
            bool forceFullWindow, IReadOnlyDictionary<int, int> activeItems, IReadOnlyDictionary<int, int> activeGold,
            IReadOnlyDictionary<int, int> botSellerOccupancy, CancellationToken cancellationToken)
        {
            var seller = new CharacterId(AuctionBotSellers.FirstCharacterId);
            var snapshot = new ItemSnapshot
            {
                ItemId = Equipment.ItemId, LegacyKind = 1, Type = ItemTraits.Equipment, IsPile = false, Count = 1,
                Durability = Equipment.Durability, SealFlag = 1, InstanceValue = 999999999, Marker16 = -1,
                RandomOptionChangedIndex = byte.MaxValue,
            };
            return ValueTask.FromResult(new AuctionRestockPlan(
            [
                new AuctionRestockDraft(AuctionMarket.Items, seller, new AccountId(0), Encoding.UTF8.GetBytes("测试卖家"),
                    Equipment.ItemId, 1, 0, new AuctionPricing(null, 10_000), 0, 500, now, now.AddHours(48), snapshot,
                    Abstractions.Auction.AuctionRestockItemCategory.Equipment),
            ], now.AddDays(-1)));
        }
    }

    private sealed class FakeAuctionStore : IAuctionDomainStore
    {
        private readonly List<AuctionListing> active = [];
        public int Active => active.Count;
        public ValueTask<AuctionListingId> InsertAsync(AuctionListing listing, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<AuctionListing?> FindAsync(AuctionListingId listing, CancellationToken cancellationToken) => ValueTask.FromResult<AuctionListing?>(null);
        public ValueTask<int> CountActiveAsync(CharacterId seller, AuctionMarket market, CancellationToken cancellationToken) => ValueTask.FromResult(0);
        public ValueTask<IReadOnlyDictionary<int,int>> CountActiveByItemAsync(AuctionMarket market, DateTimeOffset now, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyDictionary<int,int>>(new Dictionary<int,int>());
        public ValueTask<IReadOnlyDictionary<int,int>> CountActiveByBotSellerAsync(DateTimeOffset now, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyDictionary<int,int>>(new Dictionary<int,int>());
        public ValueTask<IReadOnlyList<AuctionListing>> ExpiredBotListingsAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<AuctionListing>>([]);
        public ValueTask<IReadOnlyList<AuctionListing>> ActiveBotListingsAsync(IReadOnlyList<int>? itemIds, AuctionMarket? market, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<AuctionListing>>(active.ToArray());
        public ValueTask<int> DeleteBotListingsAsync(IReadOnlyList<AuctionListingId> listings, CancellationToken cancellationToken)
        {
            var ids = listings.Select(listing => listing.Value).ToHashSet();
            var removed = active.RemoveAll(listing => ids.Contains(listing.Id.Value));
            return ValueTask.FromResult(removed);
        }
        public ValueTask<IReadOnlyList<AuctionListingId>> InsertRestockAsync(IReadOnlyList<AuctionListing> listings, CancellationToken cancellationToken)
        {
            var ids = new List<AuctionListingId>(listings.Count);
            foreach (var listing in listings)
            {
                var id = new AuctionListingId(active.Count + 1);
                active.Add(listing with { Id = id });
                ids.Add(id);
            }
            return ValueTask.FromResult<IReadOnlyList<AuctionListingId>>(ids);
        }
        public ValueTask<AuctionRestockLiveSummary> ReadRestockSummaryAsync(DateTimeOffset now, CancellationToken cancellationToken) => ValueTask.FromResult(new AuctionRestockLiveSummary(Active, 0, 0, Active == 0 ? 0 : 1, Active));
        public ValueTask<bool> SetBidAsync(AuctionListingId listing, long amount, CharacterId bidder, AccountId bidderAccount, CancellationToken cancellationToken) => ValueTask.FromResult(false);
        public ValueTask<bool> CloseAsync(AuctionListingId listing, AuctionListingState state, DateTimeOffset at, CancellationToken cancellationToken) => ValueTask.FromResult(false);
        public ValueTask RecordTradeAsync(AuctionListing listing, int quantity, long price, long fee, CharacterId buyer, DateTimeOffset at, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<IReadOnlyList<AuctionListingId>> DueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<AuctionListingId>>([]);
        public ValueTask<IReadOnlyList<AuctionListing>> ActiveAsync(AuctionMarket market, IReadOnlyList<int>? itemIds, DateTimeOffset now, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<AuctionListing>>([]);
        public ValueTask<IReadOnlyList<AuctionListing>> ActiveBySellerAsync(CharacterId seller, AuctionMarket market, int limit, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<AuctionListing>>([]);
        public ValueTask<IReadOnlyList<AuctionListing>> ActiveByTopBidderAsync(CharacterId bidder, AuctionMarket market, int limit, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<AuctionListing>>([]);
        public ValueTask<(long Price, long Quantity)> TradedSinceAsync(AuctionMarket market, int itemId, DateTimeOffset since, CancellationToken cancellationToken) => ValueTask.FromResult((0L, 0L));
        public ValueTask<bool> HasActiveObligationsAsync(CharacterId character, CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }

}
