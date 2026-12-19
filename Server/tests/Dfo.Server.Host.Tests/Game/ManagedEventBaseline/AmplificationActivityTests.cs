using System.Net;
using System.Text.Json;
using Dfo.Server.Application.Events.Features.Amplification;
using Dfo.Server.Data.Events;
using Dfo.Server.Protocol.Game.CharacterBuffs;
using Dfo.Server.Protocol.Game.ManagedEvents;
using Dfo.Server.Testing;

namespace Dfo.Server.Host.Tests.Game.ManagedEventBaseline;

[Trait("Category", "Unit")]
public sealed class AmplificationActivityTests
{
    private static readonly int Id = AmplificationEvent.Definition.EventId;
    private const string Type = "npc-amplification";

    [Fact]
    public async Task Gm_window_refreshes_exact_icon_and_calendar_at_entry_and_both_edges()
    {
        await using var server = await ManagedEventBaselineHost.StartAsync();
        await server.SeedPlayerAsync();
        await server.ConnectPlayerAsync();
        var start = server.Now.AddMinutes(2);
        var end = start.AddHours(1);
        var configure = new EventChange(Id, 0, "configure", "增幅活动", "增幅", "", "", "", start, end,
            JsonSerializer.SerializeToElement(new { successBonusPoints = 10, failureProtectionPercent = 100 }));

        foreach (var invalid in new[] { "{}", "null", "[]", """{"successBonusPoints":1}""",
            """{"successBonusPoints":-1,"failureProtectionPercent":0}""",
            """{"successBonusPoints":0,"failureProtectionPercent":101}""",
            """{"successBonusPoints":1.5,"failureProtectionPercent":0}""",
            """{"successBonusPoints":10,"failureProtectionPercent":"100"}""" })
        {
            using var response = await server.ChangeAsGmAsync(configure with { Parameters = JsonSerializer.Deserialize<JsonElement>(invalid) });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        await Change(configure);
        await Change(new(Id, 1, "enable"));
        Assert.DoesNotContain(await server.EntryAsync(), IsAdded);
        await server.ReconcileAsync(Type, start);
        AssertIcon(0x01E8);
        var description = Assert.Single(server.SelectedMessages.OfType<EventInformationMessage>())
            .Information.Single(info => info.EventId == Id).Description;
        Assert.Contains("10 个百分点", description);
        Assert.Contains("100%", description);
        Assert.Single(await server.EntryAsync(), IsAdded);
        Assert.Single(await server.TownReturnAsync(), IsAdded);
        Assert.Equal(1, await server.AmplificationIconsAfterFatigueAsync(dungeonEntry: true));
        Assert.Equal(0, await server.AmplificationIconsAfterFatigueAsync(dungeonEntry: false));
        await Change(configure with
        {
            ExpectedRevision = 2,
            Parameters = JsonSerializer.SerializeToElement(new { successBonusPoints = 0, failureProtectionPercent = 25 })
        });
        AssertIcon(0x01E8);
        Assert.Contains("25%", Assert.Single(server.SelectedMessages.OfType<EventInformationMessage>())
            .Information.Single(info => info.EventId == Id).Description);
        await Change(new(Id, 3, "disable"));
        AssertIcon(0x01E9);
        Assert.DoesNotContain(await server.TownReturnAsync(), IsAdded);
        Assert.Equal(0, await server.AmplificationIconsAfterFatigueAsync(dungeonEntry: true));
        await Change(new(Id, 4, "enable"));
        AssertIcon(0x01E8);
        await server.ReconcileAsync(Type, end);
        AssertIcon(0x01E9);
        Assert.DoesNotContain(await server.EntryAsync(), IsAdded);

        static bool IsAdded(string line) => line.Contains(" 0:01E8 ", StringComparison.Ordinal)
            && line.EndsWith("0180710000000000000000000000000000", StringComparison.Ordinal);

        void AssertIcon(ushort opcode)
        {
            var frame = Assert.Single(server.SelectedFrames, frame => frame[0] == 0 && BitConverter.ToUInt16(frame, 1) == opcode);
            Assert.Equal(opcode == 0x01E8 ? "0180710000000000000000000000000000" : "0180710000",
                Convert.ToHexString(frame.AsSpan(15)));
        }

        async Task Change(EventChange change)
        {
            using var response = await server.ChangeAsGmAsync(change);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            Assert.Equal(1, await server.DrainConfigurationRefreshAsync());
        }
    }
}

internal sealed partial class ManagedEventBaselineHost
{
    internal Task<int> AmplificationIconsAfterFatigueAsync(bool dungeonEntry) =>
        TestGameplay.RunAsync(Services, async () =>
            (await Get<ManagedEventClientProjection>().AfterFatigueAsync(Session, Now, default, dungeonEntry))
                .OfType<CharacterBuffAdded>().Count(buff => buff.BuffId == 29056));
}
