using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dfo.Server.Testing;

namespace Dfo.Server.Host.Tests;

public sealed partial class GmOfficialMailHttpTests
{
    private static object WholeServer(Guid id, string title = "全服补偿", int gold = 50) =>
        new { requestId = id, title, body = "感谢陪伴", allPlayers = true, recipientIds = Array.Empty<int>(), items = Array.Empty<object>(), gold };

    [Fact]
    public async Task WholeServerSendMailsEveryUndeletedCharacterOnceAndRecordsItsAudienceSize()
    {
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail");
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var login = await Login(host); var id = Guid.NewGuid();
        using var response = await host.PostAsync("/api/gm/v1/mail/send", login.Csrf, WholeServer(id));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var receipt = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("receipt");
        Assert.Equal(46, receipt.GetProperty("allPlayersCount").GetInt32());
        Assert.Empty(receipt.GetProperty("recipients").EnumerateArray());
        Assert.Equal(new[] { "46" }, await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));
        Assert.Equal(new[] { "46" }, await host.ReadAsync("SELECT COUNT(DISTINCT receiver_character_id) FROM mailbox_messages;"));
        Assert.Equal(new[] { "0" }, await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages WHERE receiver_character_id IN (45,46);"));
        Assert.Equal(new[] { "1" }, await host.ReadAsync("SELECT COUNT(*) FROM gm_mail_operations;"));
        Assert.Equal(new[] { "46" }, await host.ReadAsync("SELECT COUNT(*) FROM mailbox_attachments WHERE asset_kind='gold' AND gold_amount=50;"));
        Assert.Equal(new[] { "全服发送：已向 46 个角色发送" }, await host.ReadAsync("SELECT reason FROM gm_audit WHERE action='SendOfficialMail' AND outcome='Succeeded';"));
        using var replay = await host.PostAsync("/api/gm/v1/mail/send", login.Csrf, WholeServer(id));
        Assert.True((await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("replayed").GetBoolean());
        Assert.Equal(new[] { "46" }, await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));
    }

    [Fact]
    public async Task WholeServerPreviewCountsTheAudienceItNeverEnumerates()
    {
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail");
        await GmPlayerDirectoryHttpTests.SeedAsync(host); var login = await Login(host);
        using var preview = await host.PostAsync("/api/gm/v1/mail/preview", login.Csrf, WholeServer(Guid.Empty, gold: 100));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var value = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(46, value.GetProperty("allPlayersCount").GetInt32());
        Assert.Empty(value.GetProperty("recipients").EnumerateArray());
        Assert.Equal(4600, value.GetProperty("totalGold").GetInt64());
        Assert.Equal(0, value.GetProperty("totalItems").GetInt64());
        Assert.Equal(new[] { "0" }, await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));
    }

    [Fact]
    public async Task WholeServerScopeAndExplicitRecipientsAreMutuallyExclusiveAndAnEmptyServerIsRefused()
    {
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail");
        var login = await Login(host);
        using var empty = await host.PostAsync("/api/gm/v1/mail/preview", login.Csrf, WholeServer(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("全服没有可接收邮件的角色", (await empty.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var both = new { requestId = Guid.NewGuid(), title = "全服补偿", body = "感谢陪伴", allPlayers = true, recipientIds = new[] { 1 }, items = Array.Empty<object>(), gold = 50 };
        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostAsync("/api/gm/v1/mail/preview", login.Csrf, both)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostAsync("/api/gm/v1/mail/send", login.Csrf, both)).StatusCode);
        Assert.Equal(new[] { "0" }, await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));
        Assert.Equal(new[] { "0" }, await host.ReadAsync("SELECT COUNT(*) FROM gm_mail_operations;"));
    }

    [Fact]
    public async Task WholeServerSendPagesForwardWithoutSkippingOrRepeatingACharacter()
    {
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail");
        await GmPlayerDirectoryHttpTests.SeedAsync(host);
        var sql = new StringBuilder();
        for (var id = 100; id < 520; id++) sql.Append($"INSERT INTO characters(character_id,account_id,name) VALUES({id},1,'批量{id}');");
        await host.ExecuteAsync(sql.ToString());
        var login = await Login(host);
        using var response = await host.PostAsync("/api/gm/v1/mail/send", login.Csrf, WholeServer(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(466, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("receipt").GetProperty("allPlayersCount").GetInt32());
        Assert.Equal(new[] { "466" }, await host.ReadAsync("SELECT COUNT(*) FROM mailbox_messages;"));
        Assert.Equal(new[] { "466" }, await host.ReadAsync("SELECT COUNT(DISTINCT receiver_character_id) FROM mailbox_messages;"));
    }

    [Fact]
    public async Task WholeServerScopeSurvivesADraftButNeverAContentTemplate()
    {
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail");
        await GmPlayerDirectoryHttpTests.SeedAsync(host); var login = await Login(host);
        var input = new { title = "全服补偿", body = "感谢陪伴", allPlayers = true, recipientIds = Array.Empty<int>(), items = Array.Empty<object>(), gold = 0, expectedRevision = 0 };
        Assert.Equal(HttpStatusCode.OK, (await Write(host, "PUT", "/draft", login.Csrf, input)).StatusCode);
        Assert.True((await host.Client.GetFromJsonAsync<JsonElement>("/api/gm/v1/mail/draft")).GetProperty("input").GetProperty("allPlayers").GetBoolean());
        using var created = await host.PostAsync("/api/gm/v1/mail/templates", login.Csrf,
            new { title = "全服补偿", body = "感谢陪伴", allPlayers = true, recipientIds = Array.Empty<int>(), items = Array.Empty<object>(), gold = 0, expectedRevision = 0, name = "全服模板" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var template = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("input");
        // The default scope is omitted, so a template can never carry the whole-server flag.
        Assert.False(template.TryGetProperty("allPlayers", out _));
        Assert.Empty(template.GetProperty("recipientIds").EnumerateArray());
    }

    [Fact]
    public async Task LastOperationReturnsTheNewestCommittedSendAndNothingBeforeTheFirstOne()
    {
        var clock = new GmTestClock();
        await using var host = await GmTestHost.StartAsync(permissions: "SendMail", clock: clock);
        await GmPlayerDirectoryHttpTests.SeedAsync(host); var login = await Login(host);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/api/gm/v1/mail/operations/last")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.PostAsync("/api/gm/v1/mail/send", login.Csrf, Payload(Guid.NewGuid(), [1], title: "单发"))).StatusCode);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await host.PostAsync("/api/gm/v1/mail/send", login.Csrf, WholeServer(Guid.NewGuid(), "全服标题"))).StatusCode);
        var last = await host.Client.GetFromJsonAsync<JsonElement>("/api/gm/v1/mail/operations/last");
        Assert.Equal("全服标题", last.GetProperty("input").GetProperty("title").GetString());
        Assert.True(last.GetProperty("input").GetProperty("allPlayers").GetBoolean());
        Assert.Equal(46, last.GetProperty("allPlayersCount").GetInt32());
        var history = await host.Client.GetFromJsonAsync<JsonElement>("/api/gm/v1/mail/operations?page=1&pageSize=20");
        Assert.Equal(last.GetProperty("requestId").GetGuid(), history.GetProperty("items")[0].GetProperty("requestId").GetGuid());
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await host.PostAsync("/api/gm/v1/mail/send", login.Csrf, Payload(Guid.NewGuid(), [2], title: "再次单发"))).StatusCode);
        var explicitOnly = await host.Client.GetFromJsonAsync<JsonElement>("/api/gm/v1/mail/operations/last");
        Assert.Equal("再次单发", explicitOnly.GetProperty("input").GetProperty("title").GetString());
        Assert.False(explicitOnly.TryGetProperty("allPlayersCount", out _));
        Assert.Equal(1, explicitOnly.GetProperty("recipients").GetArrayLength());
    }
}
