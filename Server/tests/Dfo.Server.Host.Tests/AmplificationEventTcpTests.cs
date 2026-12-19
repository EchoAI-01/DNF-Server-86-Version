using System.Text.Json;
using Dfo.Server.Application.Events.Features.Amplification;
using Dfo.Server.Testing;

namespace Dfo.Server.Host.Tests;

public sealed class AmplificationEventTcpTests
{
    [PvfFact]
    public async Task Selection_receives_calendar_and_amplification_icon_on_the_game_connection()
    {
        await using var host = await EndToEndHostHarness.StartAsync();
        await host.VerifyAmplificationIconAsync();
    }
}

internal sealed partial class EndToEndHostHarness
{
    public async Task VerifyAmplificationIconAsync()
    {
        using var client = await OpenGuildRepresentativePlayerAsync("amplify-fixture", register: true);
        var stream = client.GetStream();
        await CreateGuildFixtureCharactersAsync(stream, "AmplifyFixture");
        var definition = AmplificationEvent.Definition;
        var now = DateTimeOffset.UtcNow;
        await using (var database = await OpenFixtureDatabaseAsync())
        await using (var seed = database.CreateCommand())
        {
            seed.CommandText = """
                INSERT INTO event_configuration(event_id,revision,input,parameters)
                VALUES(@id,1,@input,@parameters);
                """;
            seed.Parameters.AddWithValue("@id", definition.EventId);
            seed.Parameters.AddWithValue("@input", JsonSerializer.Serialize(definition.InitialConfiguration with
            {
                Enabled = true, StartsAt = now.AddHours(-1), EndsAt = now.AddHours(1)
            }));
            seed.Parameters.AddWithValue("@parameters", """{"successBonusPoints":10,"failureProtectionPercent":50}""");
            Assert.Equal(1, await seed.ExecuteNonQueryAsync(timeout.Token));
        }

        await stream.WriteAsync(EncodeGameClientFrame(1, 4, [0, 0], sequence: 2), timeout.Token);
        Assert.Equal((byte)1, (await ReadUntilAsync(stream, 1, 4)).Body[0]);
        Assert.Contains(definition.EventId, ReadEventIds((await ReadUntilAsync(stream, 0, 0x006C, maximumFrames: 512)).Body));
        var buff = await ReadUntilAsync(stream, 0, 0x01E8);
        Assert.Equal(Convert.FromHexString("01F9030000000000000000000000000000"), buff.Body);
    }
}
