using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dfo.Server.Testing;

namespace Dfo.Server.Host.Tests;

/// <summary>
/// The per-mail cap of one item, configured in the player portal's per-item rules and obeyed by the GM official mail's
/// preview and send. The default is the item's own carry limit; a positive rule tightens it, and a rule of zero — which
/// refuses a player's own claim — leaves a GM's mail at the carry limit.
/// </summary>
public sealed class GmMailGrantLimitHttpTests
{
    private const string SettingsPath = "/api/gm/v1/player-portal/settings";

    [Fact]
    public async Task An_item_without_a_rule_grants_what_one_pile_of_it_holds_and_no_more()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();

        using var sent = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1000 }]));
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
        using var refused = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1001 }]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("物品 3 单次最多发放 1000 个。", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal(["1"], await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));
    }

    [Fact]
    public async Task A_cap_in_the_per_item_rules_does_not_bind_a_GM_whose_grant_stops_at_the_carry_limit()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, csrf, revision: 0,
            rules: [new { itemId = 3, allowed = true, maxPerMail = 10 },
                new { itemId = 3037, allowed = true, maxPerMail = 5000 }])).StatusCode);

        // The operator's cap speaks only to players: a GM sends past it, and the carry limit is what refuses.
        using var preview = await host.PostAsync("/api/gm/v1/mail/preview", csrf, Mail(items: [new { itemId = 3, count = 11 }]));
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        using var sent = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 11 }]));
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
        using var aboveCarry = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1001 }]));
        Assert.Equal(HttpStatusCode.BadRequest, aboveCarry.StatusCode);
        Assert.Equal("物品 3 单次最多发放 1000 个。", (await aboveCarry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        // The account-shared material has no carry limit of its own, so a cap of 5000 is not its ceiling either.
        using var material = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3037, count = 1500 }]));
        Assert.True(material.IsSuccessStatusCode, await material.Content.ReadAsStringAsync());
        Assert.Equal(["11", "1500"], await host.ReadAsync("SELECT item_count FROM mailbox_attachments ORDER BY item_template_id;"));
    }

    [Fact]
    public async Task A_cap_of_zero_from_the_retired_switch_is_read_as_forbidden_and_still_saves()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        // The old "forbid" switch wrote a zero; a list carrying one still saves, and the zero reads as the switch's meaning.
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, csrf, revision: 0,
            rules: [new { itemId = 3, allowed = true, maxPerMail = 0 }, new { itemId = 3037, allowed = true, maxPerMail = 5000 }])).StatusCode);
        var saved = await JsonAsync(await host.Client.GetAsync(SettingsPath));
        var rules = saved.GetProperty("itemPolicy").GetProperty("overrides").EnumerateArray().ToArray();
        var three = Assert.Single(rules, rule => rule.GetProperty("itemId").GetInt32() == 3);
        Assert.False(three.GetProperty("allowed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, three.GetProperty("maxPerMail").ValueKind);
        Assert.Equal(5000, Assert.Single(rules, rule => rule.GetProperty("itemId").GetInt32() == 3037).GetProperty("maxPerMail").GetInt32());
        // A number that is not a cap at all is still refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(host, csrf, revision: 1,
            rules: [new { itemId = 3, allowed = true, maxPerMail = -1 }])).StatusCode);
    }

    [Fact]
    public async Task A_positive_cap_does_not_bind_a_GM_grant()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, csrf, revision: 0,
            rules: [new { itemId = 3, allowed = true, maxPerMail = 10 }])).StatusCode);

        using var sent = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 11 }]));
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
        // The carry limit, not the cap, is what refuses a GM.
        using var refused = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1001 }]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("物品 3 单次最多发放 1000 个。", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        // A player's own mail is bound by the number: PlayerPortalMailHttpTests covers that side of the rule.
    }

    [Fact]
    public async Task A_mail_sender_without_the_portal_permission_sends_at_the_carry_limit()
    {
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail");
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(SettingsPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(host, csrf, revision: 0,
            rules: [new { itemId = 3, allowed = true, maxPerMail = 10 }])).StatusCode);
        // Nothing was saved; a GM's grant stops at the carry limit either way.
        using var sent = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1000 }]));
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
    }

    private static object Mail(object[] items) => new { requestId = Guid.NewGuid(), title = "补偿", body = "测试", recipientIds = new[] { 1 }, items, gold = 0 };

    private static object Limits() => new
    {
        ceraPerGrant = 0, ceraPerDay = 0, tokenCeraPerGrant = 0, tokenCeraPerDay = 0, mailGoldPerMail = 0, mailsPerDay = 0,
    };

    /// <summary>Saves the portal settings with the given per-item rules, leaving every switch as it was.</summary>
    private static Task<HttpResponseMessage> SaveAsync(GmTestHost host, string csrf, long revision, object[] rules) =>
        host.PostAsync(SettingsPath, csrf, new
        {
            enabled = true, ceraEnabled = true, mailEnabled = true, goldEnabled = true, revision, limits = Limits(),
            itemPolicy = new { equipment = false, material = true, consumable = true, quest = true, other = true, mall = false, overrides = rules },
        });

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();
}
