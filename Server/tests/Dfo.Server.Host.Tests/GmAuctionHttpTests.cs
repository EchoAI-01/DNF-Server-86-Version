using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Application.Auction;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Auction;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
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
        await using (var denied = await GmTestHost.StartAsync(permissions: "QueryPlayers,SendMail,GrantCera",
            configureServices: FakeRules.Register))
        {
            var deniedCsrf = await GmCeraHttpTests.Login(denied);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.Client.GetAsync(SettingsPath)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsync(SettingsPath, deniedCsrf, new { configuration = AuctionRestockConfiguration.Default, revision = 0 })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsync(RestockPath, deniedCsrf)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsync(DelistPath, deniedCsrf, new { category = "Equipment" })).StatusCode);
        }

        await using var host = await GmTestHost.StartAsync(configureServices: FakeRules.Register);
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
        using (var invalid = await host.PostAsync(SettingsPath, csrf, new { configuration = settings with { MaxListingsPerSeller = 0 }, revision = 1 }))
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
        await using var host = await GmTestHost.StartAsync(configureServices: FakeRules.Register,
            configuration: new Dictionary<string, string?> { ["Auction:Restock:Enabled"] = "false" });
        var csrf = await GmCeraHttpTests.Login(host);
        using (var restock = await host.PostAsync(RestockPath, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, restock.StatusCode);
            var result = await JsonAsync(restock);
            Assert.Equal(1, result.GetProperty("inserted").GetInt32());
            Assert.Equal(1, result.GetProperty("equipment").GetInt32());
        }
        Assert.Equal(["1"], await host.ReadAsync("SELECT COUNT(*) FROM auction_listings WHERE state=0 AND seller_character_id=99000001"));
        // Equipment rows carry their snapshot in the listing; only stackable lots use custody.
        Assert.Equal(["0"], await host.ReadAsync("SELECT COUNT(*) FROM auction_custody"));

        var settings = await JsonAsync(await host.Client.GetAsync(SettingsPath));
        Assert.Equal(1, settings.GetProperty("summary").GetProperty("activeEquipmentRows").GetInt32());
        using (var delist = await host.PostAsync(DelistPath, csrf, new { category = "Equipment" }))
        {
            Assert.Equal(HttpStatusCode.OK, delist.StatusCode);
            Assert.Equal(1, (await JsonAsync(delist)).GetProperty("removed").GetInt32());
        }
        Assert.Equal(["0"], await host.ReadAsync("SELECT COUNT(*) FROM auction_listings WHERE state=0 AND seller_character_id=99000001"));
        Assert.Equal(["0"], await host.ReadAsync("SELECT COUNT(*) FROM auction_custody"));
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
            AuctionItemFamily.Weapon, true, false);

        internal static void Register(IServiceCollection services) =>
            services.AddSingleton<IAuctionRestockRuleService>(new FakeRules());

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
}
