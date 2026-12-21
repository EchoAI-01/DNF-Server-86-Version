using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dfo.Server.Testing;

namespace Dfo.Server.Host.Tests;

/// <summary>The per-item single-grant ceilings: configured through the GM route, obeyed by preview and send, audited, and closed to non-full administrators.</summary>
public sealed class GmMailGrantSettingsHttpTests
{
    private const string Path_ = "/api/gm/v1/mail/grant-limits";

    [Fact]
    public async Task An_item_without_a_configured_ceiling_reads_as_no_ceiling_and_sends_up_to_the_shared_one()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();

        using var read = await host.Client.GetAsync(Path_);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var empty = await read.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, empty.GetProperty("revision").GetInt64());
        Assert.Empty(empty.GetProperty("items").EnumerateArray());

        using var refused = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1001 }]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("物品 3 单次最多发放 1000 个。", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal(["0"], await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));
    }

    [Fact]
    public async Task A_configured_ceiling_is_obeyed_by_the_send_and_the_page_shows_what_it_really_allows()
    {
        await using var host = await GmTestHost.StartAsync();
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();

        using var saved = await Write(host, csrf, new { expectedRevision = 0, limits = new[] { new { itemId = 3, maximumCount = 10 }, new { itemId = 3037, maximumCount = 5000 } } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var view = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, view.GetProperty("revision").GetInt64());
        Assert.Equal("operator", view.GetProperty("updatedBy").GetString());
        var items = view.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal([3, 3037], items.Select(item => item.GetProperty("itemId").GetInt32()).ToArray());
        // Item 3 is one 1000-piece pile, so a ceiling above that still allows 1000; the shared material takes the whole ceiling.
        Assert.Equal([10, 5000], items.Select(item => item.GetProperty("effectiveMaximumCount").GetInt32()).ToArray());

        using var refused = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 11 }]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("物品 3 单次最多发放 10 个。", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal(["0"], await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));

        using var widened = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3037, count = 1500 }, new { itemId = 3, count = 10 }]));
        Assert.True(widened.IsSuccessStatusCode, await widened.Content.ReadAsStringAsync());
        Assert.Equal(["10", "1500"], await host.ReadAsync("SELECT item_count FROM mailbox_attachments ORDER BY item_template_id;"));
        Assert.Equal(["ChangeMailGrantLimits"], await host.ReadAsync("SELECT action FROM gm_audit WHERE action='ChangeMailGrantLimits';"));
    }

    [Fact]
    public async Task Saving_checks_the_revision_the_page_read_and_refuses_a_list_that_cannot_be_stored()
    {
        await using var host = await GmTestHost.StartAsync();
        var csrf = await host.SignInAsync();

        using var first = await Write(host, csrf, new { expectedRevision = 0, limits = new[] { new { itemId = 3, maximumCount = 10 } } });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var stale = await Write(host, csrf, new { expectedRevision = 0, limits = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(["1"], await host.ReadAsync("SELECT revision FROM gm_mail_grant_settings WHERE id=1;"));

        using var twice = await Write(host, csrf, new { expectedRevision = 1, limits = new[] { new { itemId = 3, maximumCount = 10 }, new { itemId = 3, maximumCount = 20 } } });
        Assert.Equal(HttpStatusCode.BadRequest, twice.StatusCode);
        using var unknown = await Write(host, csrf, new { expectedRevision = 1, limits = new[] { new { itemId = 3, maximumCount = 10 } }, extra = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        // A refused save leaves the stored document and its revision as they were.
        using var read = await host.Client.GetAsync(Path_);
        Assert.Equal(1, (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt64());
        Assert.Equal(["1"], await host.ReadAsync("SELECT revision FROM gm_mail_grant_settings WHERE id=1;"));
    }

    [Fact]
    public async Task Only_a_full_administrator_reads_or_changes_the_ceilings_while_a_mail_sender_still_obeys_them()
    {
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail");
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var csrf = await host.SignInAsync();
        using var read = await host.Client.GetAsync(Path_);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        using var written = await Write(host, csrf, new { expectedRevision = 0, limits = new[] { new { itemId = 3, maximumCount = 10 } } });
        Assert.Equal(HttpStatusCode.Forbidden, written.StatusCode);
        Assert.Equal(["0"], await host.ReadAsync("SELECT COUNT(*) FROM gm_mail_grant_settings;"));

        // A send still goes through: no ceiling is configured, so the shared one applies.
        using var sent = await host.PostAsync("/api/gm/v1/mail/send", csrf, Mail(items: [new { itemId = 3, count = 1000 }]));
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
    }

    private static object Mail(object[] items) => new { requestId = Guid.NewGuid(), title = "补偿", body = "测试", recipientIds = new[] { 1 }, items, gold = 0 };

    private static Task<HttpResponseMessage> Write(GmTestHost host, string csrf, object payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, Path_) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-GM-CSRF", csrf);
        return host.Client.SendAsync(request);
    }
}
