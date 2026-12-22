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
    public async Task A_cap_in_the_per_item_rules_is_obeyed_by_the_preview_and_the_send()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, csrf, revision: 0,
            rules: [new { itemId = 3, allowed = true, maxPerMail = 10 },
                new { itemId = 3037, allowed = true, maxPerMail = 5000 }])).StatusCode);

        using var preview = await host.PostAsync("/api/gm/v1/mail/preview", csrf, Mail(items: [new { itemId = 3, count = 11 }]));
        Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
        Assert.Equal("物品 3 单次最多发放 10 个。", (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        using var refused = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 11 }]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(["0"], await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));

        // The tightened item goes out at its cap, and the account-shared material takes the whole cap it was given.
        using var sent = await host.PostAsync("/api/gm/v1/mail/send", csrf,
            Mail(items: [new { itemId = 3037, count = 1500 }, new { itemId = 3, count = 10 }]));
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
        Assert.Equal(["10", "1500"], await host.ReadAsync("SELECT item_count FROM mailbox_attachments ORDER BY item_template_id;"));
    }

    [Fact]
    public async Task A_cap_of_zero_only_closes_the_players_claim_and_leaves_a_GM_at_the_carry_limit()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, csrf, revision: 0,
            rules: [new { itemId = 3, allowed = true, maxPerMail = 0 }])).StatusCode);

        // A GM is the highest authority: the operator's switch does not stop the mail, so the carry limit answers.
        using var atCarry = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1000 }]));
        Assert.True(atCarry.IsSuccessStatusCode, await atCarry.Content.ReadAsStringAsync());
        using var aboveCarry = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1001 }]));
        Assert.Equal(HttpStatusCode.BadRequest, aboveCarry.StatusCode);
        Assert.Equal("物品 3 单次最多发放 1000 个。", (await aboveCarry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal(["1"], await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));

        // The rule reads back as the one number it is, and the audit counts how many rules close the claim.
        var saved = await JsonAsync(await host.Client.GetAsync(SettingsPath));
        var rule = Assert.Single(saved.GetProperty("itemPolicy").GetProperty("overrides").EnumerateArray());
        Assert.Equal(0, rule.GetProperty("maxPerMail").GetInt32());
        Assert.Equal(["ChangePlayerPortal"], await host.ReadAsync("SELECT action FROM gm_audit WHERE action='ChangePlayerPortal';"));
    }

    [Fact]
    public async Task A_positive_cap_is_obeyed_by_a_GM_and_a_player_alike()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, csrf, revision: 0,
            rules: [new { itemId = 3, allowed = true, maxPerMail = 10 }])).StatusCode);

        using var refused = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 11 }]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("物品 3 单次最多发放 10 个。", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        using var sent = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 10 }]));
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
        // A player's own mail is bound by the same number: PlayerPortalMailHttpTests covers that side of the rule.
    }

    [Fact]
    public async Task A_mail_sender_without_the_portal_permission_still_obeys_the_rules_a_full_administrator_saved()
    {
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail");
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(SettingsPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(host, csrf, revision: 0,
            rules: [new { itemId = 3, allowed = true, maxPerMail = 10 }])).StatusCode);
        // Nothing was saved, so the item keeps its own carry limit.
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
